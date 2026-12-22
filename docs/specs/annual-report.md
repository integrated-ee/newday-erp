# Annual report: financial statements as data, and the Estonian XBRL file (#89)

**Goal.** From the posted books of a fiscal year the system produces the annual report's primary statements — the
balance sheet and the income statement, with the prior year as comparatives — checks them, and writes the XBRL
instance file that the authority's portal accepts. A person downloads the file and uploads it by hand. The core knows
statements, lines, account mappings, periods and comparatives, and nothing about any country. The Estonian pack
supplies the et-gaap statements, their taxonomy elements, the default mapping of its chart of accounts, and the
checks and file details the e-Business Register needs.

**Status.** Draft by the spec author, 13 Dec 2026, for #89. Revised the same day after the spec review of PR #733
(blocking 1–5, should-fix 1–12 and the minors). For Villem's approval (`villem-approved`); then `code-reviewer`
reviews it before the test author starts (process step 4). Errata of 21 Dec 2026 (E1–E12, *Errata: the et-gaap 2026
package*) settle what increment B left open; the text they correct is corrected in place and names its erratum. Errata
of 22 Dec 2026 (E14–E19, *Errata: the file's currency and values*, #822) add the base currency, the values of the
portal's file and whole euros, corrected in place in the same way.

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
| **A. Annual report framework (core)** | Reporting (with a new project reference to Ledger, decision 12), Host (scope `reporting.admin` gains the two commands), Contracts, a test module in `tests/`; no Kernel or Kernel.Abstractions change (decision 8) | AR1–AR59, AR80–AR82, invariants AR100–AR105 | The definition and format slots, the account-line decision rule, the mapping and comparatives records with their commands, the computation (balance sheet and income statement, current and prior year), the checks, the generic XBRL 2.1 instance writer, the preview read and the file download over REST and MCP. Proved with a test definition `T-AR` and a test format |
| **B. Estonian annual report (et-gaap)** | Localization.EE, a conformance test project | EE1–EE29 | The et-gaap 2026 statements (balance sheet; income statement scheme 1) as data with their element names, the default mapping of the EE chart, the EE checks and file details, and a conformance test that validates generated files with Arelle against the taxonomy package committed in that project once its licence is confirmed (E7), and the notices tool's section for that package |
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
     which line of a definition an account feeds. A slot's initial value is a pure function of the request
     (`ProviderSlot.Chained(name, initial, check)`), so the caller gathers everything the built-in rule needs into the
     request (`AnnualReportLineRequest`, *Model*): the company, the definition code and version, the account number,
     name and category, the company's mapping row for the account (or null), the definition's default line for it (or
     null), and the version's mappable lines with their statement kinds. The built-in rule answers the company row,
     else the default line, else none, with its source. The slot's check (rule-bindings decision 7) runs on **provider
     steps only, never on the initial value**: it refuses a line that is not one of the request's mappable lines, or a
     line of the wrong statement for the account's category (decision 6), and the read fails with
     `kernel.rule-result-invalid` (AR27). Because the check runs on every provider step, it lets through a result
     whose line equals the request's company row or default line: a provider that passes the built-in answer on
     (`previous`) must not turn a stale company row or default into a refusal of the whole read, so the computation
     reports it instead (AR33c). A company row or default that does not fit is the built-in answer, which is
     not checked by the slot, so the computation checks it after the slot and reports it as a read error
     (`annual-report.mapping-wrong-statement` or `annual-report.mapping-line-retired`, AR33). An outside app binds its
     own provider with `rule-binding.set` (for example, mapping by account tags). The slot is asked once per account
     that has an amount in either column (not for every account of the chart), in one rule session per read, so a
     read costs one binding read plus one call per such account.
4. **The XBRL writer is generic and in the core.** XBRL 2.1 is an international standard, not a country's. Reporting
   ships `XbrlInstanceWriter`, a pure function from an `XbrlInstance` (schema reference, namespaces, entity scheme and
   identifier, contexts, unit, facts) to bytes, written with `System.Xml` (no new dependency). A localization's format
   builds the `XbrlInstance` from the computed report and its own data (schema reference, namespace, entity scheme,
   file name) and may add its own errors. The design doc keys a mapping by element **and context dimensions**, so a
   context carries an explicit list of dimension members (`XbrlContext(Id, Period, Members)`, each member a dimension
   QName and a member QName) that the format defines; a line may carry `Members` the format puts on its facts'
   contexts. The core never interprets members: the writer only writes them in canonical order (sorted by dimension
   QName, as `xbrldi:explicitMember` in the context's `xbrli:scenario`). So increment B can add dimensions without
   reopening the core. The writer's output is canonical (decision 15).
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
   earlier one. It is computed as two legs, each an existing kernel read with one closing mode:
   - the **opening leg**: every line dated before the year's first day, closing entries included
     (`ClosingEntries.Include`, to first day − 1);
   - the **movement leg**: the net of the lines within [first day, last day], closing entries excluded
     (`ClosingEntries.Exclude`).

   Their sum is the balance before the year's own close, because a fiscal year's closing entries are dated within it
   (year-end decision 5). So:
   - the `YearResult` line shows the year's result whether or not the year has been closed (#71), and closing or
     reopening the year never changes the report or the file (AR100);
   - an equity account that a close credited in an earlier year (Estonia: 2990) holds results of earlier years not yet
     distributed, so it feeds the retained earnings line, not the year's result (EE default mapping, decision 19);
   - an income or expense account with a balance at the year's first day (an earlier year not closed, or lines dated
     before the first fiscal year) is on no line: the read reports `annual-report.earlier-result-not-closed` (AR31).

   An income statement column is the movement leg alone (`ClosingEntries.Exclude`), as the standard `IS`. The
   `YearResult` line's value is the movement leg summed over every income and expense account, flipped (a profit is
   positive), plus the two legs of any accounts the company mapped to it.
8. **One pure computation, used by the read and by the filing handler; explain by legs.**
   `AnnualReportComputation.Compute` is a pure function of the definition version, the rule's answers, the account
   chart (number, name, category) and four leg totals in all — two per column (opening and movement, current and
   prior) — each a list of `(account, net)` in account order, giving the statements, errors and warnings. The format
   and the writer then give the file. The legs are:
   - current opening: `From` null, `To` first day − 1, closing entries included;
   - current movement: first day to last day, closing entries excluded;
   - the same two for the prior year (only when the prior column comes from the books).

   Where the totals come from:
   - **The read** gets them from the existing `ReadScope.Explain.ReadJournalBatchAsync`, one batch with four
     `JournalLineQuery` totals (the legs above, `KnownAt` = the read instant: `knownAt` when given, else the run's
     instant), `Position: true`, `PositionAt` = that instant. That is one snapshot, the journal position the preview
     shows, and exactly the queries the legs' `CellQuery` explain with. Each leg's `JournalAccountTotals` gives the
     per-account nets. So `knownAt` is honoured (AR7).
   - **The filing handler** (`annual-report.record-filing`) reads `IReadContext.LedgerBalances(from, to, mode)` for the
     same four legs (opening with `from` = `DateOnly.MinValue`), which records them in its read set, and sums the
     `LedgerBalanceRows` over the global slots per account. It asks the line rule through `reads.Provide`.

   Both are sums over the same committed lines, so with `knownAt` null and nothing posted in between the preview's
   hash equals the handler's (AR65); a posting in between changes the handler's and it refuses (AR68). The read asks
   the rule through the read's rule session (`ReadScope.Rules`). No Kernel or Kernel.Abstractions change; the report
   engine (`ReportService`) does not compute the amounts.
   **Explain:** every amount from the books carries its legs, a list of `CellQuery` built from the same queries:
   - a balance sheet `Mapped` line: two (opening: `Measure` Net, the line's accounts, `From` null, `To` first day − 1,
     `ClosingEntries` Include; movement: `From` first day, `To` last day, `ClosingEntries` Exclude);
   - an income statement line: one (movement);
   - the `YearResult` line: up to three — the movement over every income and expense account (flipped), and, when
     the company mapped accounts to it, those accounts' opening and movement legs;
   - a `Total` line or an entered amount: none (a total explains to its operand lines).

   Each leg is explained by the existing `POST /reports/explain` (`explain_report_cell`), unchanged. `CellQuery` is
   not changed.
9. **Comparatives come from the books or from an entered record.** The prior year of fiscal year Y is found by
   explicit dates, never by "one year earlier" (`ReportPeriod.PriorYear` is not used): it is the fiscal year
   (Finance's `FiscalYears.Containing`) that contains Y's first day − 1, with its own first and last day, so an
   irregular prior year works (AR46).
   - When the company has an `annual-report.comparatives/{company}:{definitionCode}:{fiscalYearStart yyyy-MM-dd}`
     record, keyed by the first day of **Y** (the year whose report shows them, so the read can find it without
     knowing the prior year), the prior column is that record (source `entered`), whole: the record's prior first and
     last day, its amounts for `Mapped` and `YearResult` lines, totals computed by the definition's formulas, no
     explain. This is for a company whose earlier years are not in New Day: it types in the figures of the report it
     filed last year.
   - Else, when a fiscal year contains Y's first day − 1, the prior column is computed from the books as the current
     one (source `books`).
   - Else there is no prior column (source `none`) and the read warns `annual-report.no-comparatives` (a company's
     first year needs none).

   The record is set with `annual-report.set-comparatives` (scope `reporting.admin`), which carries Y's first day and
   the prior year's first day; the prior year's last day is Y's first day − 1. A record and books for the same year:
   the record wins and the read warns `annual-report.comparatives-entered` (AR43).
10. **Every account with an amount must be mapped.** An account with a non-zero amount in a column computed from the
    books (balance for asset, liability and equity accounts; net change for income and expense accounts) and no line
    from the rule is an error `annual-report.account-unmapped`, one per account, in account order, naming the account,
    its name, the amount and the column, and suggesting `annual-report.set-mapping` with the definition and the
    account. Accounts with zero amounts need no mapping. This is the design doc's coverage check at read time, where
    the chart and the balances are known.
11. **Versions of a definition.** The slot may offer several definitions with one code: its versions, as tax returns
    (`TaxReturnVersions`). A report uses the version with the greatest `ValidFrom` on or before the read's `on` date
    (the date of filing; default the company's today). The regulation ties a taxonomy to the periods it applies to,
    not to the upload day; for the 2026 report the rule gives the right version all the same (Q5, E8). `on` is an
    explicit input, so a read is still a function of its inputs. An `on` earlier than every `ValidFrom` is refused
    `annual-report.no-version` (field `on`).
12. **The fiscal year must have ended to file, not to look.** The preview works for any fiscal year and warns
    `annual-report.year-not-ended` while `on` is on or before the year's last day, and `annual-report.year-not-closed`
    while the year is open in the ledger (#71). Neither stops the file being written. The year's ledger state comes
    from the Ledger module's `ledger.year-end/{company}:{start}` state: Reporting gains a project reference to Ledger
    (Ledger references only Kernel.Abstractions, Finance and Payments, so there is no cycle), as it already references
    Tax returns for the period to file. Without the Ledger module installed there is no warning.
    `annual-report.record-filing` refuses `on` ≤ the year's last day: handlers have no clock, so `on` is the command's
    own field (the preview's `on`, default the company's today in the client), recorded in the event.
13. **Errors stop the file; warnings do not.** The read returns the statements, every error and every warning. When
    there is at least one error, `file` is null and the download answers 400 with the errors. Errors: unmapped
    accounts (decision 10), a mapping that no longer fits (AR33), an earlier result not closed (decision 7), a failed
    definition check (`annual-report.check-failed`, one per check and column, args `check`, `left`, `right`,
    `difference`, `column`; a column's checks are not evaluated while that column has an unmapped account, a mapping
    that no longer fits or an earlier result not closed, because they would fail only for that reason), and the
    format's own errors. The core has no error of its own for a missing registration number: it passes the filer's
    registration number (or null) to the format, and the format refuses, as KMD's format does
    (`localization.ee.kmd-registration-code-required`). A failed check on an entered comparatives column is an error
    too: the file would not be accepted. The core passes the company's base currency on in the same way and does not
    judge it (E14). A format can also give warnings: the read adds them after its own (E18).
14. **The download is a read; filing is recorded by a person.** Generating the file writes nothing, so it is a read
    (`GET`), available to every caller with `reporting.read`, agents included: the design doc's
    `reporting.export-annual-xbrl` is this read, not a command (Q8). What changes state is
    `annual-report.record-filing` (increment C): a person states that they uploaded exactly this file; the event keeps
    the file (decision 17).
15. **Same books, same bytes.** The file is a pure function of: the committed journal at the read instant, the
    definition version, the effective mapping (record version and rule binding), the comparatives record version, the
    company's name and registration number, the fiscal year and `on`. The writer's output is canonical: UTF-8 without
    BOM, `\n` line ends, two-space indentation, a fixed namespace order (below), contexts in a fixed order with fixed
    ids, one unit `EUR`, facts in statement and line order (current before prior), amounts in invariant culture with
    exactly two decimals (`decimals="2"`), or as many as the format states, 0 to 2 (E17), and no timestamp, generator
    version, read instant or random id anywhere in the file. The preview carries the file's `sha256:<hex>`.
    - **Namespaces**, declared on the root in this order: `xbrli` `http://www.xbrl.org/2003/instance`, `link`
      `http://www.xbrl.org/2003/linkbase`, `xlink` `http://www.w3.org/1999/xlink`, `iso4217`
      `http://www.xbrl.org/2003/iso4217`, `xbrldi` `http://xbrl.org/2006/xbrldi` (only when some context has members),
      then the format's namespaces in the order the format lists them.
    - **Element order:** `link:schemaRef`, then the contexts, then `xbrli:unit id="EUR"`, then the facts.
    - **Contexts:** `CY_END` (instant, current last day), `CY` (current year), `PY_END`, `PY` (only when there is a
      prior column); a context with members gets the base id plus `-` and a number from 2 (`CY_END-2`), numbered in
      order of first use by the facts, and is written right after its base context (before the next base context).
      Only contexts that some fact uses are written.
    - **Facts:** one per (line, column): a balance sheet line's facts use `CY_END` / `PY_END`, an income statement
      line's `CY` / `PY`. A fact is written when its amount, as the file states it, is not zero or the line is
      `Required`; a column that does not exist (prior source `none`) has no facts, required or not. `Heading` lines have
      none.
16. **Scope: micro and small undertakings, primary statements only.** The definitions cover the balance sheet and the
    income statement by nature. The cash flow statement and the statement of changes in equity are not computed (Q3):
    neither a micro nor a small undertaking has to present them (RPS §15(2¹), E8). Notes, the management report, the
    profit allocation proposal, signatures and the submission itself are out of scope (*Not in this spec*).
17. **The filing record keeps the exact file.** `annual-report.filed-by-hand` carries the file name, media type,
    content and hash, the definition code and version, the fiscal year and `on`. Small (tens of kilobytes) and the only
    proof of what was filed if the books change later. A filing never locks anything: the books can still change
    (until the year is hard-closed), and the year's page then shows that the current file differs from the last one
    filed (AR72).
18. **Validation against the taxonomy is a test, not a run-time step, in these increments.** Increment A checks
    structure in-process (decisions 10 and 13). Increment B adds a conformance test that validates the EE scenarios'
    files with Arelle (Apache-2.0) against the taxonomy package. The package is committed unmodified in the
    conformance test project, once the product owner has confirmed its licence, and pinned by SHA-256; nothing is
    fetched (Q1, E7). The run-time Arelle sidecar of the design doc is deferred (Q4).
    - **Where it runs.** The conformance tests sit in their own project, `tests/NewDay.Conformance.EE.Tests`, every
      class marked `[Trait("Category", "Conformance")]`. They need Docker and a container image with Python and a
      pinned `arelle-release`, built from a Dockerfile in that project (the first build needs the network for the
      Python packages; the validation runs without one). Full CI (`tools/main-ci.sh`) runs the project because it is
      in `NewDay.slnx`, all of whose tests it runs. Fast CI does not run it for a change in Localization.EE:
      `tools/local-ci.sh` selects `tests/<source project>.Tests` and `tests/<source project>.*.Tests`, which is why
      the name does not begin with `NewDay.Localization.EE`. Fast CI does run it when its own files change, when a
      build-wide file such as `NewDay.slnx` changes (so once in increment B's own PR), and with
      `NEWDAY_CI_FAST_DEPENDENTS=1`. A developer runs it with `tools/annual-report-conformance.sh`. When the package
      is missing or its SHA-256 differs the tests fail with a message naming the file; they never pass silently.
    - **New dependency (test-only, never shipped):** Arelle (`arelle-release` on PyPI, Apache-2.0), inside the test
      container only; listed in the increment B PR as CLAUDE.md requires, with its own dependencies. Those with a
      licence off the usual list: `certifi` (MPL-2.0, allowed for tools that never ship), `numpy` (BSD-3-Clause with
      parts under 0BSD, MIT, Zlib and CC0-1.0), `pillow` (MIT-CMU), `regex` (Apache-2.0 and CNRI-Python) and
      `typing_extensions` (PSF-2.0); all but the first need the product owner's approval. No NuGet package is added.
19. **Estonia: what the pack supplies.** Localization.EE offers one definition code, `EE-ANNUAL`, for an *osaühing*
    (private limited company; its label says so, other legal forms are not covered: E10), version `ValidFrom`
    2026-01-01 for the et-gaap 2026 package (`et-gaap_2026-01-01.zip`, published at xbrl.eesti.ee, effective 1 Jan
    2026); the format `ee-xbrl`; the default mapping of its chart (EE section); the entity identifier scheme
    (E15) and the schema reference (E1); the file name; and its checks (EE section). The definition and its default
    mapping are data offered through the slot, not setup pack steps, so a new pack version is not needed and existing
    companies get them at once. A company that adds an account outside the shipped chart maps it, or the read lists it
    as unmapped.

## Model

### Commands

| Command | Fields | Actor, scope | Writes |
| --- | --- | --- | --- |
| `annual-report.set-mapping` | `definition` (code), `rows`: `[{account, line}]`; `line` null removes the company's row (back to the default) | person or agent, `reporting.admin` | a new version of `annual-report.mapping/{company}:{definition}`; nothing when no row changes |
| `annual-report.set-comparatives` | `definition`, `fiscalYearStart` (the year whose report shows them), `priorStart`, `amounts`: `[{line, amount}]` (empty list removes the record's amounts: a version with none, read as no record) | person or agent, `reporting.admin` | a new version of `annual-report.comparatives/{company}:{definition}:{fiscalYearStart}` holding `priorStart`, `priorEnd` (= `fiscalYearStart` − 1) and the amounts in the order given; the same period and amounts again give no new version |

| `annual-report.record-filing` (C) | `definition`, `fiscalYearStart`, `on`, `expectedHash` | **person only**, new scope `annual-report.file` | `annual-report.filed-by-hand` on `annual-report.year/{company}:{definition}:{fiscalYearStart}` |

The scope `reporting.admin` (`ScopeCatalog`, which lists exact command names) gains `annual-report.set-mapping` and
`annual-report.set-comparatives` next to `reporting.define-report`.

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
- a fiscal year of the company starts on `fiscalYearStart`; else `annual-report.fiscal-year-not-found`
  (field `fiscalYearStart`);
- `priorStart` < `fiscalYearStart` and the prior period (`priorStart` to `fiscalYearStart` − 1) is at most 18 months;
  else `annual-report.comparatives-period-invalid` (field `priorStart`);
- each line is a `Mapped` or `YearResult` line of the latest version; else `annual-report.line-unknown`
  (field `amounts[i].line`); no line twice; else `annual-report.comparatives-duplicate-line`;
- amounts have at most two decimals; else `annual-report.amount-precision` (field `amounts[i].amount`).
  Amounts are entered as reported (signed per the line, as the filed report shows them), not as journal nets.

`annual-report.record-filing` (increment C):
- person only; else `annual-report.person-required` (rule `file-by-person`);
- the fiscal year exists and starts on `fiscalYearStart`; else `annual-report.fiscal-year-not-found`;
- `on` is after its last day; else `annual-report.year-not-ended` (decision 12: `on` is the command's field; handlers
  have no clock);
- the report computed now (with `on`, by `AnnualReportComputation` over `IReadContext.LedgerBalances` summed per
  account, decision 8)
  has no errors; else those errors;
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
| `GET /annual-reports/{definition}/{fiscalYearStart}?on=&knownAt=` | `get_annual_report` | `AnnualReportPreview`: definition code and version, taxonomy, `on`, fiscal year and prior year (dates, comparatives source `books`/`entered`/`none`), statements with lines (code, element, labels, kind, current, prior, each amount with its legs — a list of `CellQuery`: two for a balance sheet `Mapped` line, one for an income statement line, up to three for the `YearResult` line, none for a total or an entered amount (decision 8) — and, for a total, its operand lines), errors, warnings, `file` ({fileName, mediaType, content, sha256}) or null, journal position, read instant |
| `GET /annual-reports/{definition}/{fiscalYearStart}/file?on=&knownAt=` | `download_annual_report` (a binary tool, like `download_payment_file`; the same bytes as `get_annual_report`'s `file.content`) | the file's bytes, `Content-Disposition: attachment` with the file name, `X-Content-Type-Options: nosniff`, media type `application/xml` when the format's is, otherwise `application/octet-stream` (the two the contract lists); 400 with the errors when the file cannot be written |
| `GET /annual-reports/{definition}/mapping?fiscalYearStart=` | `get_annual_report_mapping` | every account of the chart in account order: number, name, category, effective line (or none), source (`company`, `default`, `rule`, `none`), the company row if any, and its amounts in the given year (both columns, from the books); unmapped accounts with an amount flagged |

`{fiscalYearStart}` has no route constraint: the literal segment of `…/{definition}/mapping` takes precedence over the
parameter, so it never matches the report route, and the handler parses `yyyy-MM-dd`, answering 400
`contract.invalid-payload` otherwise (erratum, increment A review).

Errors of the reads: `annual-report.definition-unknown`, `annual-report.fiscal-year-not-found`,
`annual-report.no-version`, `report.known-at-too-recent`; HTTP 404 for an unknown definition or year, 400 otherwise.

### Slots and the format

```text
AnnualReportDefinitionRequest(CompanyId Company, string Country)
AnnualReportFormatRequest(string Code)
AnnualReportLineRequest(CompanyId Company, string Definition, DateOnly Version,
                        string Account, string AccountName, AccountCategory Category,
                        string? CompanyLine,                      // the company's mapping row, or null
                        string? DefaultLine,                      // the definition's default for the account, or null
                        IReadOnlyList<MappableLine> Lines)        // the version's Mapped and YearResult lines
MappableLine(string Code, StatementKind Statement)                // BalanceAtEnd | ChangeOverYear
AnnualReportLineResult(string? Line, AnnualReportLineSource Source)   // Company | Default | Rule | None
// initial: CompanyLine → Company, else DefaultLine → Default, else None. Pure over the request.
// check (provider steps only): Line null; or Line equals CompanyLine or DefaultLine (the built-in's answer passed
// through, reported by the computation as in AR33); or in Lines with a Statement that fits Category.

IAnnualReportFormat { string Code; AnnualReportFormatResult Write(AnnualReportFormatInput input); }
AnnualReportFormatInput(definition version, computed report (statements, lines, current and prior amounts,
                        fiscal year and prior year dates), filer (name, registration number or null, country), on,
                        currency)                               // the company's base currency, ISO 4217 (E14)
XbrlInstance(SchemaRef, Namespaces, EntityScheme, EntityIdentifier, Period dates (CY, PY or null), Facts,
             Decimals = 2)                                      // 0, 1 or 2; the same for every fact (E17)
// No contexts in the contract: the writer derives them from the facts' ContextBase and Members (decision 15).
XbrlFact(Element, ContextBase /* CY_END | CY | PY_END | PY */, IReadOnlyList<XbrlMember> Members, decimal Value)
XbrlMember(string Dimension, string Member)                          // QNames, written as xbrldi:explicitMember
AnnualReportFormatResult(AnnualReportFile? File, IReadOnlyList<TypedError> Errors)
                        { IReadOnlyList<TypedError> Warnings = [] }   // added to the read's; they stop nothing (E18)
AnnualReportFile(string FileName, string MediaType, string Content, string Sha256)
```

The format gets amounts already signed and totalled; it never reads the journal.

### Errors

Every error has English and Estonian texts and a next step (`[Text]`, `[NextStep]`).

| Code | Where | Field | Rule | Args | Suggestion |
| --- | --- | --- | --- | --- | --- |
| `annual-report.definition-unknown` | commands, reads | `definition` | `definition-offered` | `definition` | none |
| `annual-report.no-version` | reads, filing | `on` | `version-in-force` | `definition`, `on`, `first` | none |
| `annual-report.fiscal-year-not-found` | reads, commands | `fiscalYearStart` | `fiscal-year-exists` | `start` | `company.open-fiscal-year` |
| `annual-report.line-unknown` | commands | `rows[i].line` / `amounts[i].line` | `line-mappable` | `line`, `definition` | none |
| `annual-report.mapping-wrong-statement` | `set-mapping`; read (AR33) | `rows[i].line`; read: `mapping` | `mapping-fits-statement` | `account`, `category`, `line`, `statement` | `annual-report.set-mapping` (`definition`, `account`) |
| `annual-report.mapping-line-retired` | read | `mapping` | `line-mappable` | `account`, `line`, `version` | `annual-report.set-mapping` (`definition`, `account`) |
| `annual-report.mapping-duplicate-account`, `annual-report.mapping-too-many-rows` | `set-mapping` | `rows[i].account` / `rows` | `mapping-rows` | `account` / `count` | none |
| `annual-report.comparatives-period-invalid`, `annual-report.comparatives-duplicate-line`, `annual-report.amount-precision` | `set-comparatives` | `priorStart` / `amounts[i].line` / `amounts[i].amount` | `comparatives-valid` | `priorStart`, `fiscalYearStart` / `line` / `amount` | none |
| `annual-report.account-unmapped` | read | `mapping` | `account-mapped` | `account`, `name`, `amount`, `column` (`current`, `prior`) | `annual-report.set-mapping` (`definition`, `account`) |
| `annual-report.earlier-result-not-closed` | read | `fiscalYearStart` | `earlier-years-closed` | `amount`, `asOf` (the column's first day), `column` | `year-end.close` (`start` of the year before that column's year) |
| `annual-report.check-failed` | read | `statements` | the check's code | `check`, `left`, `right`, `difference`, `column` | none |
| `annual-report.person-required` | `record-filing` | none | `file-by-person` | — | none |
| `annual-report.year-not-ended` | warning on read; error on `record-filing` | `on` | `year-ended` | `end`, `on` | none |
| `annual-report.file-changed` | `record-filing` | `expectedHash` | `file-unchanged` | `expected`, `actual` | none |
| `annual-report.year-not-closed` (warning) | read | `fiscalYearStart` | `year-closed` | `start` | `year-end.close` (`start`) |
| `annual-report.no-comparatives`, `annual-report.comparatives-entered` (warnings) | read | `fiscalYearStart` | `comparatives` | `priorStart` (only `comparatives-entered`: with no comparatives there is no prior start, and an argument without a value is left out) | `annual-report.set-comparatives` |
| `annual-report.year-partly-booked` (warning) | read | `fiscalYearStart` | `year-booked` | `firstEntry` | none |
| `annual-report.format-unavailable` (erratum) | read | `definition` | `format-installed` | `format` | none |
| `annual-report.format-invalid` (erratum) | read | `definition` | `format-valid` | `reason`, and `prefix` or `element` where known | none |

`annual-report.format-unavailable`: no installed module writes the definition's format (the format slot answered
null); the read has no file. `annual-report.format-invalid`: the format built an XBRL instance the core writer refuses
(`XbrlInstanceWriter.Check`: a namespace prefix that is empty, the core's own — `xbrli`, `link`, `xlink`, `iso4217`,
`xbrldi`, `xml`, `xmlns` — or declared twice; an element or dimension with no declared prefix; an unknown context
base; a prior context without a prior year; `Decimals` other than 0, 1 or 2; an amount with more decimals than
`Decimals`, which the writer never rounds). The read reports it with no file instead of failing. A suggestion names its
command and a reason; the arguments in brackets in the Suggestion column are guidance for the reason's text, which for
`earlier-result-not-closed` names no date (the year before the column's year is not always known to the read).

`annual-report.year-partly-booked` warns when the fiscal year's **first month** (its first day to the day before the
same day of the next month) has no journal line at all and a later date of the year has one; `firstEntry` is the
year's earliest line. A company that moved to New Day during the year must have booked the months before (for example
an opening balance journal on the first day and monthly summary journals), or the income statement covers only part
of the year. A company that simply had no transactions in its first month gets the warning too, which is acceptable
for a warning.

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
| AR1 | Givens | `get_annual_report` `T-AR` 2026-01-01, `on` 2027-03-15 | Version 2020-01-01; statements `BS` then `IS` with the table above in the current column; prior source `none`, prior amounts null; warnings exactly `annual-report.no-comparatives` (priorStart null) and `annual-report.year-not-closed` (start 2026-01-01) — no `year-partly-booked`, because January 2026 has E1 (5 Jan); errors empty; `file` not null |
| AR2 | Givens | AR1, the legs of `CASH` current, each sent to `explain_report_cell` | Two legs: opening `{Cell (CASH, current-open), Measure Net, Accounts [1000], From null, To 2025-12-31, KnownAt = the read instant, Dimensions [], FlipSign false, Operands [], ClosingEntries Include}` explains to 0.00 with no lines; movement `{…, Accounts [1000], From 2026-01-01, To 2026-12-31, ClosingEntries Exclude}` explains to 2940.00 = E1 2500.00 + E4 1240.00 − E5 800.00. The line's amount is the sum of the legs |
| AR2a | Givens | The legs of `ASSETS` | None: a total lists its operand lines `CASH`, `RECEIVABLES` |
| AR3 | Givens | Explain `RESULT` current (its one movement leg over every income and expense account, flipped) | Explains to 3000 −1500.00, 4000 +300.00, 4100 +800.00 (nets over 2026, closing entries excluded), flipped: 400.00 |
| AR4 | Givens; YE10 (2026 closed, entry `YE2026-12`) | AR1 | The same statements and the same `file` byte for byte (decision 7); warnings exactly `annual-report.no-comparatives` |
| AR5 | AR4, then `year-end.reopen` (reversal posted) | AR1 | The same file as AR1 and AR4 |
| AR6 | Givens; fiscal year 2025 with E0 (30 Jun 2025: 1000 +100.00 / 3100 −100.00), closed (`YE2025-12`: 3100 +100.00 / 2950 −100.00) | AR1 | Current: `CASH` 3040.00, `ASSETS` 3660.00, `RETAINED` 100.00, `RESULT` 400.00, `EQUITY` 3000.00, `LIAB_EQ` 3660.00. Prior (source `books`, 2025-01-01–2025-12-31): `CASH` 100.00, `ASSETS` 100.00, `RETAINED` 0.00, `RESULT` 100.00, `LIAB_EQ` 100.00; `OTHER_INCOME` 100.00, `PROFIT` 100.00. No warnings about comparatives |
| AR7 | Givens; a journal on 31 Dec 2026: 4100 +50.00 (DEPT ADMIN) / 1000 −50.00 committed at T2 | AR1 with `knownAt` before T2; then without | First the AR1 statements; then `STAFF` −850.00, `PROFIT` 350.00, `CASH` 2890.00, `RESULT` 350.00; both files differ only in those facts |
| AR8 | Givens; a journal 15 Jan 2027: 1000 +70.00 / 3000 −70.00 | AR1 | Unchanged: 2027 is outside the year |
| AR9 | AR6's givens; the company maps 2950 to `CAPITAL` (`set-mapping`) | AR1 | Current `CAPITAL` 2600.00 and `RETAINED` 0.00 (instead of 2500.00 and 100.00); every total unchanged; the file differs only in those two facts (the `RETAINED` fact is gone: zero, not required) |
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
| AR31 | Givens; fiscal year 2025 with E0, **not** closed | AR1 | Errors exactly [`annual-report.earlier-result-not-closed` (amount −100.00, asOf 2026-01-01, column current, suggestion `year-end.close` 2025-01-01)]; the current column's checks are not evaluated; the prior column (2025, from the books) passes its checks. `file` null. After `year-end.close` 2025: AR6 |
| AR32 | Givens; account 1700 added with no amounts | AR1 | No error: a zero account need not be mapped |
| AR33 | (a) Givens; account 1700 Equipment (asset) mapped to `CASH`; then 1700's category changed to expense (`account.update`, allowed while it has no lines) and 1700 +100.00 / 1000 −100.00 posted on 31 Dec 2026. (b) AR6's givens (2025 closed, so 2950 holds −100.00); the company's row 2950 → `RETAINED` saved while the test module offers only version 2020-01-01; then the test host is rebuilt with the test module also offering version 2027-01-01 of `T-AR`, which has no `RETAINED` line and whose `EQUITY` formula is `CAPITAL + RESULT` (a newer module version) | (a) AR1; (b) AR1 (its `on` 2027-03-15 picks 2027-01-01) | (a) Error `annual-report.mapping-wrong-statement` (field `mapping`, account 1700, category expense, line `CASH`, statement BS). (b) Error `annual-report.mapping-line-retired` (field `mapping`, account 2950, line `RETAINED`, version 2027-01-01). Both suggest `annual-report.set-mapping`; `file` null; neither is `kernel.rule-result-invalid`, because the slot's check does not apply to the built-in answer (decision 3). A wrong row on an account without amounts is listed by `get_annual_report_mapping` but is not an error of the report |
| AR33c | AR26's binding (`t.by-name`, passing `previous` on for every account but 1000) and AR33(a) | AR1 | As AR33(a): error `annual-report.mapping-wrong-statement` for 1700, not `kernel.rule-result-invalid`: the provider passed on the built-in's company row, which the check lets through (decision 3) |
| AR34 | Givens; the company has no registration number | AR1 | The test format's own error `t.registration-required` (field `registrationNumber`, suggestion `company.set-details`); the core adds none; statements returned; `file` null |
| AR35 | Givens; the test format returns error `t.format-refused` | AR1 | That error in `errors`; `file` null |
| AR36 | Givens | AR1 with `on` 2026-12-20 | Warnings exactly `annual-report.year-not-ended` (end 2026-12-31, on 2026-12-20), `annual-report.no-comparatives`, `annual-report.year-not-closed`; `file` not null |
| AR37 | Givens, but E1 dated 5 Feb 2026 instead of 5 Jan (January 2026 has no line) | AR1 | Warning `annual-report.year-partly-booked` (firstEntry 2026-02-05) besides AR1's. With E1 on 31 Jan 2026: no such warning. Only the current year is checked |
| AR38 | Givens | `get_annual_report` `T-AR` 2026-02-01 | 404 `annual-report.fiscal-year-not-found` (start 2026-02-01) |
| AR39 | Givens | `get_annual_report` `NOPE` 2026-01-01; `T-AR` with `on` 2019-12-31 | 404 `annual-report.definition-unknown`; 400 `annual-report.no-version` (on 2019-12-31, first 2020-01-01) |

## 4. Comparatives (increment A)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR40 | Givens (no 2025 in the books) | `annual-report.set-comparatives` `T-AR` fiscalYearStart 2026-01-01, priorStart 2025-01-01, amounts [`CASH` 900.00, `PAYABLES` 200.00, `CAPITAL` 2500.00, `RETAINED` −1900.00, `RESULT` 100.00, `REVENUE` 1000.00, `MATERIALS` −900.00] | Version 1 of `annual-report.comparatives/{company}:T-AR:2026-01-01` with priorStart 2025-01-01, priorEnd 2025-12-31 |
| AR41 | AR40 | AR1 | Prior source `entered` (2025-01-01–2025-12-31): `CASH` 900.00, `RECEIVABLES` 0.00, `ASSETS` 900.00, `PAYABLES` 200.00, `EQUITY` 700.00, `LIAB_EQ` 900.00, `PROFIT` 100.00; prior legs empty; no `no-comparatives` warning; the file has contexts `PY_END` and `PY` |
| AR42 | AR40 with `RETAINED` −2000.00 | AR1 | Errors `annual-report.check-failed` (`balance-sheet-balances`, column prior, left 900.00, right 800.00, difference 100.00); `file` null |
| AR43 | AR6's books (2025 in the books) and AR40's record | AR1 | Prior from the record; warning `annual-report.comparatives-entered` (priorStart 2025-01-01) |
| AR44 | AR40 | `set-comparatives` fiscalYearStart 2026-01-01 with amounts [] | Version 2 of the same record with no amounts; AR1 is back to source `none` (or `books` under AR6's givens) |
| AR45 | — | `set-comparatives` fiscalYearStart 2026-01-01 with priorStart 2026-01-01; priorStart 2024-06-01 (19 months); fiscalYearStart 2026-02-01; `ASSETS` (a total); `CASH` twice; 10.005 | `annual-report.comparatives-period-invalid` (priorStart); the same; `annual-report.fiscal-year-not-found` (fiscalYearStart); `annual-report.line-unknown`; `annual-report.comparatives-duplicate-line`; `annual-report.amount-precision` |
| AR46 | Givens (no 2025 in the books); the company's previous financial year was irregular | `set-comparatives` fiscalYearStart 2026-01-01, priorStart 2025-07-01, AR40's amounts; then AR1 | Prior column 2025-07-01–2025-12-31: contexts `PY_END` instant 2025-12-31, `PY` 2025-07-01–2025-12-31. (From the books the same follows from the prior fiscal year's own dates once Finance has fiscal years of other lengths, #541) |

## 5. The file (increment A)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR50 | Givens | AR1's file | Equal to the golden file `tests/…/AnnualReports/Golden/AR50.xbrl`, which is: the XML declaration; root `xbrli:xbrl` declaring `xbrli`, `link`, `xlink`, `iso4217`, then the test format's `t` (`http://example.test/t`), in that order (no `xbrldi`: no members); `link:schemaRef` (`xlink:type="simple"`, `xlink:href="http://example.test/t-2020.xsd"`); contexts `CY_END` (instant 2026-12-31) and `CY` (2026-01-01 to 2026-12-31), each with entity identifier `TEST-0001` scheme `http://example.test/id`; unit `EUR` (`iso4217:EUR`); facts, each `contextRef`, `unitRef="EUR"`, `decimals="2"`: `t:Cash` 2940.00, `t:Receivables` 620.00, `t:Assets` 3560.00, `t:Payables` 660.00, `t:Capital` 2500.00, `t:YearResult` 400.00, `t:Equity` 2900.00, `t:LiabilitiesAndEquity` 3560.00 on `CY_END`; `t:Revenue` 1500.00, `t:Materials` -300.00, `t:Staff` -800.00, `t:Profit` 400.00 on `CY`. No `t:OtherIncome` or `t:Retained` (zero, not required); no prior facts (no prior column) |
| AR50a | Givens; `T-AR`'s `RESULT` line carries the member `t:ScopeAxis` = `t:Separate` | AR1's file | `xbrldi` declared after `iso4217`; a context `CY_END-2` (instant 2026-12-31, `xbrli:scenario` with `xbrldi:explicitMember dimension="t:ScopeAxis"` `t:Separate`) written after `CY_END` and before `CY`; `t:YearResult` uses it |
| AR51 | Givens | AR1 twice, and once with `knownAt` a minute later (nothing posted in between), and on another server instance | Byte-identical files and equal `sha256` |
| AR52 | AR6 | AR1's file | Adds contexts `PY_END` (2025-12-31) and `PY` (2025); each line's current fact comes before its prior fact |
| AR53 | Givens | `GET /annual-reports/T-AR/2026-01-01/file?on=2027-03-15` | 200, body equal to `file.content`'s UTF-8 bytes, `Content-Type: application/xml`, `Content-Disposition: attachment; filename="t-TEST-0001-2026.xbrl"`, `X-Content-Type-Options: nosniff` |
| AR54 | AR30 | The download | 400 with AR30's errors |
| AR55 | Givens | `get_annual_report` over MCP and over REST | Equal answers (same contract); the MCP tool list has `list_annual_reports`, `get_annual_report`, `get_annual_report_mapping`, `download_annual_report`, and the command tools `annual_report_set_mapping` and `annual_report_set_comparatives` (MCP command tool names replace `.` and `-` with `_`) |
| AR56 | Givens; another company B with its own books | AR1 in company A | Nothing of B (isolation, as R87) |
| AR57 | Givens | Simulate `set-mapping` (AR20) | Returns the record version it would save; nothing written; `get_annual_report_mapping` unchanged. Reads see committed state only; a committed mapping change is undone by setting the row again (AR22) |
| AR58 | Givens; the company name contains `<&>"` | AR1's file | Well-formed XML (names escaped); the company name is not written to the file unless the format writes it (the test format does not) |
| AR59 | Random books with amounts in cents (property) | AR1 | Every line amount is the exact sum of the posted cents of its accounts; the computation has no rounding step |
| AR80 | Givens, but the company's base currency is SEK; the test format notes the input it gets | AR1; `annual-report.record-filing` with the preview's hash, simulated and executed | The input's currency is `SEK` each time (`EUR` with the Givens as they are). The core adds no error and no warning to AR1's; the file is written and the filing recorded, because the test format does not mind the currency (E14) |
| AR81 | An `XbrlInstance` with `Decimals` 0 and amounts of 1520.00, −80 and 0 | The writer | Every fact has `decimals="0"`; the values are `1520`, `-80` and `0`. With an amount of 1519.80, or with `Decimals` −1 or 3: `annual-report.format-invalid`, for the amount naming the element; nothing is rounded. Without `Decimals`: two decimals, and AR50's golden file does not change (E17) |
| AR82 | Givens; the test format gives two warnings with its file | AR1; `annual-report.record-filing` | Both warnings after the read's own, in the format's order; no error; the same file and the same filing as without them. When the format refuses (AR35), and when the report has an error of its own (AR30): the error, both warnings, `file` null (E18) |

## 6. Estonia (increment B)

### The definition `EE-ANNUAL`, version 2026-01-01

Taxonomy `et-gaap 2026-01-01`, format `ee-xbrl`. Line codes are ours and stay across taxonomy years. The lines are
those of the package's balance sheet of a private limited company (role 201010, E16) and income statement scheme 1
(*kasumiaruande skeem 1*, role 301011), in its presentation order (E1–E3). *Element* is the local name in the
namespace `et-gaap`. The Estonian labels are those of the statement schemes in the Accounting Act's annexes 1 and 2 (a
legal act), with the *osaühing* alternative where the annex names both; the English labels are our own translations.
Where a scheme uses one label twice, the words in brackets are ours. Every balance sheet element is an instant, every
income statement element a duration; none has a dimension (E5). Lines marked + were added from the package.

| Statement | Line | Kind, sign | Element (`et-gaap:`) | Label, Estonian / English | Default mapping (EE chart) |
| --- | --- | --- | --- | --- | --- |
| `BS` | `CASH` | Mapped, Debit | `CashAndCashEquivalents` | Raha / Cash | `1000..1099` |
| | `ST_INVESTMENTS` | Mapped, Debit | `ShortTermFinancialInvestments` | Finantsinvesteeringud (lühiajalised) / Financial investments (current) | — |
| | `ST_RECEIVABLES` | Mapped, Debit | `ShortTermReceivablesAndPrepayments` | Nõuded ja ettemaksed (lühiajalised) / Receivables and prepayments (current) | `1200..1499` |
| | `INVENTORIES` | Mapped, Debit | `Inventories` | Varud / Inventories | `1500..1599` |
| | `ST_BIOLOGICAL` + | Mapped, Debit | `ShortTermBiologicalAssets` | Bioloogilised varad (lühiajalised) / Biological assets (current) | — |
| | `CURRENT_ASSETS` | Total | `CurrentAssets` | Kokku käibevarad / Total current assets | sum of the above |
| | `SUBS_AND_ASSOCIATES` + | Mapped, Debit | `InvestmentsInSubsidiariesAndAssociates` | Investeeringud tütar- ja sidusettevõtjatesse / Investments in subsidiaries and associates | — |
| | `LT_INVESTMENTS` | Mapped, Debit | `LongTermFinancialInvestments` | Finantsinvesteeringud (pikaajalised) / Financial investments (non-current) | `1600..1649` |
| | `LT_RECEIVABLES` | Mapped, Debit | `LongTermReceivablesAndPrepayments` | Nõuded ja ettemaksed (pikaajalised) / Receivables and prepayments (non-current) | `1650..1699` |
| | `INVESTMENT_PROPERTY` + | Mapped, Debit | `InvestmentProperty` | Kinnisvarainvesteeringud / Investment property | — |
| | `PPE` | Mapped, Debit | `PropertyPlantAndEquipment` | Materiaalsed põhivarad / Property, plant and equipment | `1700..1799` |
| | `LT_BIOLOGICAL` + | Mapped, Debit | `LongTermBiologicalAssets` | Bioloogilised varad (pikaajalised) / Biological assets (non-current) | — |
| | `INTANGIBLES` | Mapped, Debit | `IntangibleAssets` | Immateriaalsed põhivarad / Intangible assets | `1800..1899` |
| | `NONCURRENT_ASSETS` | Total | `NonCurrentAssets` | Kokku põhivarad / Total non-current assets | sum of the above seven |
| | `ASSETS` (required) | Total | `Assets` | Kokku varad / Total assets | `CURRENT_ASSETS + NONCURRENT_ASSETS` |
| | `ST_LOANS` | Mapped, Credit | `ShortTermLoanLiabilities` | Laenukohustised (lühiajalised) / Borrowings (current) | `2000..2099` |
| | `ST_PAYABLES` | Mapped, Credit | `ShortTermPayablesAndPrepayments` | Võlad ja ettemaksed (lühiajalised) / Payables and advances received (current) | `2100..2499` |
| | `ST_PROVISIONS` | Mapped, Credit | `ShortTermProvisions` | Eraldised (lühiajalised) / Provisions (current) | — |
| | `ST_GRANTS` + | Mapped, Credit | `ShortTermGovernmentGrants` | Sihtfinantseerimine (lühiajaline) / Government grants (current) | — |
| | `CURRENT_LIABILITIES` | Total | `CurrentLiabilities` | Kokku lühiajalised kohustised / Total current liabilities | sum of the above four |
| | `LT_LOANS` | Mapped, Credit | `LongTermLoanLiabilities` | Laenukohustised (pikaajalised) / Borrowings (non-current) | `2500..2599` |
| | `LT_PAYABLES` | Mapped, Credit | `LongTermPayablesAndPrepayments` | Võlad ja ettemaksed (pikaajalised) / Payables and advances received (non-current) | `2600..2699` |
| | `LT_PROVISIONS` | Mapped, Credit | `LongTermProvisions` | Eraldised (pikaajalised) / Provisions (non-current) | `2700..2799` |
| | `LT_GRANTS` + | Mapped, Credit | `LongTermGovernmentGrants` | Sihtfinantseerimine (pikaajaline) / Government grants (non-current) | — |
| | `LT_LIABILITIES` | Total | `NonCurrentLiabilities` | Kokku pikaajalised kohustised / Total non-current liabilities | sum of the above four |
| | `LIABILITIES` | Total | `Liabilities` | Kokku kohustised / Total liabilities | `CURRENT_LIABILITIES + LT_LIABILITIES` |
| | `ISSUED_CAPITAL` | Mapped, Credit | `IssuedCapital` | Osakapital nimiväärtuses / Share capital at nominal value | `2800..2849` |
| | `UNREGISTERED_CAPITAL` + | Mapped, Credit | `UnregisteredEquity` | Registreerimata osakapital / Share capital not yet registered | — |
| | `UNPAID_CAPITAL` + | Mapped, Credit | `UnpaidCapital` | Sissemaksmata osakapital / Unpaid share capital | — |
| | `SHARE_PREMIUM` + | Mapped, Credit | `SharePremium` | Ülekurss / Share premium | — |
| | `TREASURY_SHARES` + | Mapped, Credit | `TreasuryShares` | Oma osad / Own shares | — |
| | `STATUTORY_RESERVE` | Mapped, Credit | `StatutoryReserveCapital` | Kohustuslik reservkapital / Statutory reserve | `2850..2899` |
| | `OTHER_RESERVES` + | Mapped, Credit | `OtherReserves` | Muud reservid / Other reserves | — |
| | `OTHER_EQUITY` + | Mapped, Credit | `OtherEquity` | Muu omakapital / Other equity | — |
| | `RETAINED` | Mapped, Credit | `RetainedEarningsLoss` | Eelmiste perioodide jaotamata kasum (kahjum) / Retained earnings (loss) | `2900..2999` (2990 included: decision 7) |
| | `YEAR_RESULT` | YearResult, Credit | `AnnualPeriodProfitLoss` | Aruandeaasta kasum (kahjum) / Profit (loss) for the year | — |
| | `EQUITY` | Total | `Equity` | Kokku omakapital / Total equity | sum of the above ten |
| | `LIAB_EQUITY` (required) | Total | `LiabilitiesAndEquity` | Kokku kohustised ja omakapital / Total liabilities and equity | `LIABILITIES + EQUITY` |
| `IS` | `REVENUE` | Mapped, Credit | `Revenue` | Müügitulu / Revenue | `3000..3099` |
| | `OTHER_INCOME` | Mapped, Credit | `OtherIncome` | Muud äritulud / Other income | `3510`, `3520`, `3100..3499` |
| | `AGRI_STOCK_CHANGE` + | Mapped, Credit | `ChangesInInventoriesOfAgriculturalProduction` | Põllumajandusliku toodangu varude jääkide muutus / Change in inventories of agricultural produce | — |
| | `BIOLOGICAL_RESULT` + | Mapped, Credit | `ProfitLossFromBiologicalAssets` | Kasum (kahjum) bioloogilistelt varadelt / Gains (losses) on biological assets | — |
| | `INVENTORY_CHANGE` | Mapped, Credit | `ChangesInInventoriesOfFinishedGoodsAndWorkInProgress` | Valmis- ja lõpetamata toodangu varude jääkide muutus / Change in inventories of finished goods and work in progress | `4400` |
| | `CAPITALISED_WORK` + | Mapped, Credit | `WorkPerformedByEntityAndCapitalised` | Kapitaliseeritud väljaminekud oma tarbeks põhivarade valmistamisel / Own work capitalised | — |
| | `MATERIALS` | Mapped, Credit | `RawMaterialsAndConsumablesUsed` | Kaubad, toore, materjal ja teenused / Goods, raw materials and services | `4000..4099` |
| | `OTHER_OPEX` | Mapped, Credit | `OtherOperatingExpense` | Mitmesugused tegevuskulud / Miscellaneous operating expenses | `4100..4199` |
| | `STAFF` | Mapped, Credit | `EmployeeExpense` | Tööjõukulud / Staff costs | `4200..4299` |
| | `DEPRECIATION` | Mapped, Credit | `DepreciationAndImpairmentLossReversal` | Põhivarade kulum ja väärtuse langus / Depreciation and impairment of non-current assets | `4300..4399` |
| | `CURRENT_IMPAIRMENT` + | Mapped, Credit | `SignificantImpairmentOfCurrentAssets` | Olulised käibevara allahindlused / Significant write-downs of current assets | — |
| | `OTHER_EXPENSES` | Mapped, Credit | `OtherExpense` | Muud ärikulud / Other expenses | `4510`, `4520`, `4600..4799`, `4900..4999` |
| | `OPERATING_PROFIT` | Total | `TotalProfitLoss` | Kokku ärikasum (-kahjum) / Operating profit (loss) | sum of the above |
| | `SUBSIDIARIES_RESULT` + | Mapped, Credit | `ProfitLossFromSubsidiaries` | Kasum (kahjum) tütarettevõtjatelt / Profit (loss) from subsidiaries | — |
| | `ASSOCIATES_RESULT` + | Mapped, Credit | `ProfitLossFromAssociates` | Kasum (kahjum) sidusettevõtjatelt / Profit (loss) from associates | — |
| | `INVESTMENTS_RESULT` + | Mapped, Credit | `GainLossFromFinancialInvestments` | Kasum (kahjum) finantsinvesteeringutelt / Gains (losses) on financial investments | — |
| | `INTEREST_INCOME` + | Mapped, Credit | `InterestIncome` | Intressitulud / Interest income | — |
| | `INTEREST_EXPENSE` | Mapped, Credit | `InterestExpenses` | Intressikulud / Interest expense | — |
| | `OTHER_FINANCE` | Mapped, Credit | `OtherFinancialIncomeAndExpense` | Muud finantstulud ja -kulud / Other finance income and costs | `3500..3999`, `4500..4599` |
| | `PROFIT_BEFORE_TAX` | Total | `TotalProfitLossBeforeTax` | Kasum (kahjum) enne tulumaksustamist / Profit (loss) before tax | `OPERATING_PROFIT` + the above six |
| | `INCOME_TAX` | Mapped, Credit | `IncomeTaxExpense` | Tulumaks / Income tax | `4800..4899` |
| | `PROFIT` (required) | Total | `TotalAnnualPeriodProfitLoss` | Aruandeaasta kasum (kahjum) / Profit (loss) for the year | `PROFIT_BEFORE_TAX + INCOME_TAX` |

Checks: `balance-sheet-balances` `ASSETS = LIAB_EQUITY`; `result-matches` `YEAR_RESULT = PROFIT`. The single accounts
3510, 3520, 4510 and 4520 come before the ranges in the default mapping, because the ranges of `OTHER_FINANCE` contain
them and the first match wins (E12). This covers every account of the EE chart (pack version 22) including 1310, 1350,
2110, 2411, 3510/3520, 4030–4080 and 4510/4520 (EE16). 1350 (the tax authority prepayment account) defaults
to `ST_RECEIVABLES`; a company whose 1350 has a credit balance (tax owed) remaps it to `ST_PAYABLES` (EE10, E9). The
chart has one account for finance income and one for finance costs (3500, 4500), so interest is reported in
`OTHER_FINANCE` until the company maps an account of its own to `INTEREST_INCOME` or `INTEREST_EXPENSE`.

**The `ee-xbrl` format** writes the instance with the core writer: the schema reference
`http://xbrl.eesti.ee/taxonomy/et-gaap_2026-01-01/et-gaap-cor_2026-01-01.xsd`, the namespace
`http://xbrl.eesti.ee/taxonomy/et-gaap_2026-01-01/` with prefix `et-gaap` (E1), no dimension members (E5), the
company's registry code as the entity identifier, whole euros with `decimals="0"` (E17), and file name
`aastaaruanne-{registrikood}-{yyyy}.{extension}`. The entity identifier scheme
`http://xbrl.eesti.ee/estonian_commercial_register`, the media type `application/xml` and the extension `xbrl` (E15)
are one constructor argument of the format, which the shipped module gives; no setting or command supplies them. Without
one of them the format writes no file (EE12). Tests that are not about these values pass test values: scheme
`http://example.test/registry`, media type `application/xml`, extension `xbrl`.

**EE checks** (the format's errors; English and Estonian texts):
- `localization.ee.annual-report-registry-code-required` (the company has no registration number) and
  `localization.ee.annual-report-registry-code-invalid` (not 8 digits), field `registrationNumber`, suggestion
  `company.set-details`. The format owns them, as KMD's format owns `localization.ee.kmd-registration-code-required`;
  the core has no such error (decision 13).
- `localization.ee.annual-report-currency-not-eur` (E14): the company's base currency is not EUR. Field `baseCurrency`,
  rule `base-currency-eur`, args `currency`, no suggested command (none changes a company's base currency); the next
  step's text says to convert the figures and to enter them in the portal by hand.
- `localization.ee.annual-report-format-unconfirmed`: a value of the portal's file is missing. The shipped module gives
  all of them since E15, so no company gets this error; it keeps the format from writing a file without them. Field
  `definition`, rule `format-confirmed`, args `missing` (`entity-scheme`, `media-type`, `extension`), no suggested
  command; the next step's text says to enter the figures shown in the portal's forms by hand.
- `localization.ee.annual-report-year-before-taxonomy`: the fiscal year starts before 1 Jan 2025, and the et-gaap 2026
  taxonomy applies to periods beginning in 2025 or later (regulation no. 99 §6(4), E8). Field `fiscalYearStart`, rule
  `taxonomy-period`, args `start`, `first` (2025-01-01), no suggested command; the next step's text says to file that
  year in the portal. Only the fiscal year counts: a 2025 report may have a 2024 prior column.

With any of these errors `file` is null and the statements are still returned (decision 13). The format reports all
that apply. With every answer it gives the warning `localization.ee.annual-report-acceptance-unproven` (E18).

### Scenarios

Givens EE: a new company with the EE pack applied, country EE, registry code `12345678`, fiscal year 2026; entries of
2026 (made-up amounts): share capital 2500.00 (1020 / 2800); sales 10000.00 + VAT 2400.00 (1200 / 3000 / 2410),
received in full; purchases 3000.00 (4000 / 2100), paid; wages 4000.00 gross (4200 / 2200, 2430, 2440, 2450), social
tax 1320.00 (4210 / 2420), all paid but December's taxes 1100.00 (2420/2430/2440/2450); a laptop 1200.00 (1700 / 2100,
paid) depreciated 400.00 (4300 / 1790); bank fees 60.00 (4500 / 1020). Today 15 Mar 2027. The format has the test
values of the portal's file, except in EE12, EE19 and EE28.

Givens EE with cents: the same company with these entries of 2026 instead: share capital 2500.00 (1020 / 2800); a sale
of 500.20 + VAT 120.05 on credit (1200 / 3000 / 2410); goods 100.40 (4000 / 1020); a laptop 900.45, of which 100.40 is
still to be paid (1700 / 1020 / 2100); office costs 79.40 (4100 / 1020); a bank fee 0.35 (4500 / 1020). E17 has the
amounts.

| # | Given | When | Then |
| --- | --- | --- | --- |
| EE1 | Givens EE | `list_annual_reports` | Definition `EE-ANNUAL` (*Majandusaasta aruanne (osaühing)* / *Annual report (private limited company)*), version 2026-01-01, taxonomy `et-gaap 2026-01-01`; fiscal year 2026 ended, open |
| EE2 | Givens EE | `get_annual_report` `EE-ANNUAL` 2026-01-01 | Every account with an amount mapped by default (no errors); `ASSETS` = `LIAB_EQUITY`; `YEAR_RESULT` = `PROFIT`; `PPE` 800.00 (1700 1200.00 + 1790 −400.00); `ST_PAYABLES` includes the unpaid December taxes and 2410 |
| EE3 | Givens EE | The file | Well-formed; `link:schemaRef` and the `et-gaap` namespace as in E1; no `xbrli:scenario`; entity identifier `12345678`; scheme, media type and extension are the test values passed in, so file name `aastaaruanne-12345678-2026.xbrl`; amounts in whole euros (E17) |
| EE4 | Givens EE, no registry code | `get_annual_report` | Error `localization.ee.annual-report-registry-code-required`; `file` null. Code `1234567`: `localization.ee.annual-report-registry-code-invalid` |
| EE5 | Givens EE; 2026 closed (`year-end.close`: result to 2990) | The file | Byte-identical to EE3's (decision 7) |
| EE6 | EE5; 2027 with one sale, 2027 read with `on` 2028-03-15 | `get_annual_report` 2027 | Prior column from the books (2026); `RETAINED` current includes 2990's 2026 result; `YEAR_RESULT` current is 2027's result only |
| EE7 | Givens EE; account 1550 *Ettemaksed varude eest* added by the company | `get_annual_report` with an amount on 1550 | Mapped by default to `INVENTORIES` (range `1500..1599`); account 5000 (expense) with an amount: `annual-report.account-unmapped` (account 5000) |
| EE8 | Givens EE and office costs 200.00 (4100 / 1020) | `set-mapping` `EE-ANNUAL` [{4100, `OTHER_EXPENSES`}] | Committed; `OTHER_OPEX` −200.00 → 0.00, `OTHER_EXPENSES` 0.00 → −200.00; `PROFIT` 1020.00 before and after |
| EE9 | Givens EE, but the company moved to New Day on 10 Dec 2026: instead of the share capital entry an opening balance journal dated 1 Jan 2026 (1020 2900.00; 2200 −200.00, 2800 −2500.00, 2900 −200.00), monthly summary journals for January–November, then daily postings; 2025 entered with `set-comparatives` (priorStart 2025-01-01): `CASH` 2900.00, `ST_PAYABLES` 200.00, `ISSUED_CAPITAL` 2500.00, `YEAR_RESULT` 200.00, `REVENUE` 1000.00, `OTHER_OPEX` −800.00 | `get_annual_report` 2026 | Prior source `entered`; prior `ASSETS` = `LIAB_EQUITY` = 2900.00, `PROFIT` = `YEAR_RESULT` = 200.00; current `RETAINED` 200.00; no `comparatives-entered` warning (no 2025 books); no `year-partly-booked` warning. With the opening journal dated 10 Dec 2026 and no summaries: warning `annual-report.year-partly-booked` (firstEntry 2026-12-10) |
| EE10 | Givens EE; on 31 Dec 2026 December's taxes 1100.00 are moved from 2420–2450 to 1350 and not paid (1350 has a credit balance of 1100.00) | `get_annual_report`; then `set-mapping` `EE-ANNUAL` [{1350, `ST_PAYABLES`}] and read again | First `ST_RECEIVABLES` −1100.00, `ST_PAYABLES` 2400.00, `ASSETS` 6120.00, no error (E9). After the remap `ST_RECEIVABLES` 0.00, `ST_PAYABLES` 3500.00, `ASSETS` 7220.00 |
| EE11 | Givens EE; a customer's settlement gained 40.00 (3510) and the 31 Dec revaluation of an open vendor invoice lost 15.00 (4520) | `get_annual_report`; then `set-mapping` `EE-ANNUAL` [{4510, `OTHER_INCOME`}, {4520, `OTHER_INCOME`}] and read again | First `OTHER_INCOME` 40.00, `OTHER_EXPENSES` −15.00; after the remap `OTHER_INCOME` 25.00 (the net gain), `OTHER_EXPENSES` 0.00. Both times `OTHER_FINANCE` −60.00, `OPERATING_PROFIT` 1305.00, `PROFIT` 1245.00 (E12) |
| EE12 | Givens EE; the format without the portal's values (as shipped until E15) | `get_annual_report`; the file route with the test values | The statements as in EE2; error `localization.ee.annual-report-format-unconfirmed` (missing `entity-scheme`, `media-type`, `extension`); `file` null. With the test values passed in: no such error, and the route answers the file of EE3 |
| EE13 | A company with the EE pack and fiscal years 2024 and 2025 | `get_annual_report` 2024-01-01 and 2025-01-01, `on` 2026-03-15; 2024-01-01, `on` 2025-06-30 | 2024: the statements, error `localization.ee.annual-report-year-before-taxonomy` (start 2024-01-01, first 2025-01-01), `file` null; a year of 1 Jul 2024–30 Jun 2025 is refused the same way. 2025: no such error. The last read: `annual-report.no-version` |
| EE14 | The definition, version 2026-01-01 | Compared line by line with the 60 rows of the table above, typed into the test | Same order, code, kind, sign, required flag, element, Estonian and English label, formula operands and default mapping; no line more or less |
| EE15 | A new EE company; per `Mapped` line one entry of 10.00 on an account of its default mapping that takes journals (for a line without one, or with control accounts only, an account the test adds and maps), against 1020 (for `CASH`: 2800). Asset and cost lines, `UNPAID_CAPITAL` and `TREASURY_SHARES` are debited, all others credited | The file, once per line | The line's fact, on the line's element, is `10`; for the cost lines (`MATERIALS`, `OTHER_OPEX`, `STAFF`, `DEPRECIATION`, `CURRENT_IMPAIRMENT`, `OTHER_EXPENSES`, `INTEREST_EXPENSE`, `INCOME_TAX`), `UNPAID_CAPITAL` and `TREASURY_SHARES` it is `-10`. No other `Mapped` line has a fact except the counter account's |
| EE16 | A new EE company, nothing posted | `get_annual_report_mapping` `EE-ANNUAL` | All 53 accounts of the chart, each with source `default`: 1000, 1020 `CASH`; 1200, 1210, 1300, 1310, 1350, 1400 `ST_RECEIVABLES`; 1500–1530 `INVENTORIES`; 1700, 1790 `PPE`; 2000 `ST_LOANS`; 2100, 2110, 2200, 2300, 2410, 2411, 2420–2460 `ST_PAYABLES`; 2500 `LT_LOANS`; 2800 `ISSUED_CAPITAL`; 2850 `STATUTORY_RESERVE`; 2900, 2990 `RETAINED`; 3000 `REVENUE`; 3100, 3510, 3520 `OTHER_INCOME`; 3500, 4500 `OTHER_FINANCE`; 4000, 4030–4080 `MATERIALS`; 4100 `OTHER_OPEX`; 4200, 4210 `STAFF`; 4300 `DEPRECIATION`; 4400 `INVENTORY_CHANGE`; 4510, 4520, 4900 `OTHER_EXPENSES`; 4800 `INCOME_TAX` |
| EE17 | A company as in Givens EE, but its base currency is SEK, with these entries of 2026: share capital 2500.00 (1020 / 2800), a cash sale 1000.00 (1020 / 3000), office costs 200.00 (4100 / 1020) | `get_annual_report`; the file route; `annual-report.record-filing`, simulated and executed | The statements: `CASH` and `ASSETS` 3300.00, `ISSUED_CAPITAL` 2500.00, `YEAR_RESULT` and `PROFIT` 800.00. Errors exactly `localization.ee.annual-report-currency-not-eur` (currency `SEK`); `file` null; the route answers 400 with it; the filing is refused with it and writes nothing (E14) |
| EE18 | A format input with base currency SEK, no registry code and a fiscal year that starts on 2024-01-01 | Given straight to the format | All three errors: `localization.ee.annual-report-currency-not-eur`, `-registry-code-required`, `-year-before-taxonomy`. The currency alone: only its error, also for USD |
| EE19 | Givens EE; the modules as shipped | `get_annual_report`; the file route; `annual-report.record-filing` with the preview's hash | No errors. The file `aastaaruanne-12345678-2026.xbrl`, `application/xml`, has the identifier `12345678` with the scheme `http://xbrl.eesti.ee/estonian_commercial_register` in every context, no scenario or segment, `decimals="0"` on every fact, and the facts of EE3. The route answers 200 with the same bytes; the filing keeps them (E15) |
| EE20 | EE2, EE5, EE6, EE9 files | The conformance test: Arelle (pinned release), without network, validates each file against the committed et-gaap 2026 package (pinned SHA-256), with the linkbases of roles 201010 and 301011 loaded as E7 says | No XBRL 2.1, Dimensions 1.0 or calculation-linkbase errors. With the package missing or its SHA-256 different the test fails with a message naming the file (it never silently passes) |
| EE21 | The EE2 file with `OPERATING_PROFIT` altered by 1.00; separately, with `ASSETS` altered by 1.00 | The conformance test's validation, as EE20 | Arelle reports `xbrl.5.2.5.2:calcInconsistency`: for the first on `TotalProfitLoss` and `TotalProfitLossBeforeTax`, for the second on `Assets` (the test proves the validator is really checking, and that the linkbases were loaded: E7) |
| EE22 | A format input built by the test and given straight to the format, not from books: a non-zero amount on every line, in both columns, totals by the definition's formulas. All amounts differ, except that `YEAR_RESULT` = `PROFIT` and `ASSETS` = `LIAB_EQUITY`, as the checks require | The file, validated as EE20 | No errors: every element exists with the statement's period type, and every total is the taxonomy's own sum, also for the lines Givens EE leaves at zero. Arelle cannot see a swap inside one of the two equal pairs, or of two lines of one sum; EE14 does |
| EE23 | Givens EE with cents | `get_annual_report` | The statements in cents and the file in whole euros, line by line as in E17's table; no fact for `OTHER_FINANCE` (−0.35 is 0 in the file) |
| EE24 | EE23; 2026 closed; a cash sale of 10.60 on 3 Feb 2027 (1020 / 3000); 2027 read with `on` 2028-03-15 | The file of 2027 | The prior column has exactly the figures of EE23's file. The current column: `CASH` 1531 (1530.40), `ST_RECEIVABLES` 620 (620.25), `CURRENT_ASSETS` 2151, `PPE` and `NONCURRENT_ASSETS` 900 (900.45), `ASSETS` 3051 (3051.10); `ST_PAYABLES`, `CURRENT_LIABILITIES` and `LIABILITIES` 220 (220.45), `ISSUED_CAPITAL` 2500, `RETAINED` 320 (320.05), `YEAR_RESULT` 11 (10.60), `EQUITY` 2831 (2830.65), `LIAB_EQUITY` 3051; `REVENUE`, `OPERATING_PROFIT`, `PROFIT_BEFORE_TAX` and `PROFIT` 11 |
| EE25 | (a) A company with share capital 2500.00 and a bank fee 0.20 as its only entries. (b) A company with nothing posted. (c) A company whose only entry is office costs 3.50 (4100 / 1020). (d) Givens EE with 2800 mapped to `YEAR_RESULT` | The file; for (d) `get_annual_report` | (a) `CASH`, `CURRENT_ASSETS`, `ASSETS`, `ISSUED_CAPITAL`, `EQUITY` and `LIAB_EQUITY` 2500; `PROFIT` `0`, not `-0`; no other fact. (b) `ASSETS`, `LIAB_EQUITY` and `PROFIT` `0`, no other fact. (c) `CASH`, `CURRENT_ASSETS`, `ASSETS`, `YEAR_RESULT`, `EQUITY`, `LIAB_EQUITY`, `OTHER_OPEX`, `OPERATING_PROFIT`, `PROFIT_BEFORE_TAX` and `PROFIT` `-4`: half a euro away from zero. (d) Errors exactly `annual-report.check-failed` (`result-matches`, column current); the format does not fail on a report whose checks fail |
| EE26 | EE23's and EE24's files; and EE23's file with every fact replaced by its exact amount rounded by itself | Validated as EE20 | No errors for the two files. For the third `xbrl.5.2.5.2:calcInconsistency` on `Assets`, `LiabilitiesAndEquity` and `TotalProfitLoss` |
| EE27 | Random balanced amounts in cents on every line, in both columns, given straight to the format (property) | The file | In each column every total is the sum of its operands, `ASSETS` = `LIAB_EQUITY` and `YEAR_RESULT` = `PROFIT`; `ASSETS` is the nearest euro; every figure is less than one euro from its exact amount; an amount without cents is unchanged; a column's figures do not depend on the other column; the same input gives the same bytes |
| EE28 | The modules as shipped: Givens EE; EE7's unmapped account 5000; EE17 | `get_annual_report` | Each time the warning `localization.ee.annual-report-acceptance-unproven` (field `definition`, rule `acceptance-proven`, no args, no suggested command) once, after the read's own warnings, whether or not there is a file (E18) |
| EE29 | `tests/NewDay.Architecture.Tests/CountryTerms.cs` gains the words `et-gaap` and `xbrl.eesti.ee` | The existing country-neutral core test | Passes: no core file names them (or `EE`, `RIK`, which are already listed) |

## 7. Web and the filing record (increment C)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR60 | Givens | The *Annual report* page (`reporting.annual-report`, section Finance, *Majandusaasta aruanne*) | A year picker (fiscal years, newest ended first), the definition (when the company has several), the statements as tables with current and prior columns, warnings and errors above them, each error with its suggested action as a button (for `account-unmapped`: open the mapping editor at that account) |
| AR61 | AR60 | Click an amount | The explain panel of the Reports page (`explain_report_cell`) |
| AR62 | AR60 | *Download* | The file from the download route; disabled with the reason while there are errors |
| AR63 | AR60 | *Mapping* tab | Every account with line, source and amounts; filter "unmapped with amounts"; change a line → simulate `set-mapping` (the dialog shows the version to be saved), then commit; the statements reload |
| AR64 | AR60 | *Comparatives* tab | The prior year's `Mapped` and `YearResult` lines with input fields, the computed totals and the balance check as the person types (computed in the browser from the same formulas and shown again from the server after saving) |
| AR65 | Givens; the person has `annual-report.file` | *Record filing* (after downloading) | Simulates `annual-report.record-filing` with the preview's `on` and hash (equal to the handler's, decision 8), shows the file name and hash, then commits: `annual-report.filed-by-hand` {definition EE-ANNUAL or T-AR, version, 2026-01-01, 2026-12-31, on, filingNo 1, fileName, mediaType, content, sha256} |
| AR66 | AR65 | `record-filing` by an agent | `annual-report.person-required` |
| AR67 | Givens | `record-filing` 2026 with `on` 2026-12-31 | `annual-report.year-not-ended` (end 2026-12-31, on 2026-12-31) |
| AR68 | Givens; a posting changes 2026 after the person read the preview | `record-filing` with the old hash | `annual-report.file-changed` (expected, actual) |
| AR69 | AR30 | `record-filing` | `annual-report.account-unmapped` (the read's errors) |
| AR70 | AR65 | `record-filing` again with the current hash | `filingNo` 2 |
| AR71 | AR65 | `list_annual_reports` | 2026 lists filing 1 with date and hash; `GET /records/annual-report-year/{definition}:{start}` shows the filings, and the file of each can be downloaded as filed |
| AR72 | AR65; then a 2026 posting changes the file | AR60 | A notice: the current file differs from filing 1 (hashes differ) |
| AR73 | Givens | Labels | Every new label, error text and next step exists in English and Estonian (the label test) |
| AR74 | A report whose format warns that acceptance is not proven (E18), filed once; the same with an error that stops the current file | The page, in English and in Estonian, each tab | On every tab where a file can be downloaded, the current one or one filed earlier, the warning's text and next step are on the page |

## Invariants (property-tested, increment A)

| # | Invariant |
| --- | --- |
| AR100 | For random books, closing, reopening and closing a year again never changes its statements or its file (the warnings may change: `year-not-closed`) |
| AR101 | The same committed books, definition, mapping, comparatives and inputs give byte-identical files; reading twice, on two instances, or at a later `knownAt` with nothing committed in between changes nothing |
| AR102 | For random balanced books (the journal sums to zero), every account mapped, no balance sheet account mapped to the `YearResult` line, and every earlier year closed: `balance-sheet-balances` and `result-matches` hold |
| AR103 | For every line amount from the books, the sum of `explain_report_cell` over its legs equals the amount; every total equals its formula over its operand lines |
| AR104 | Every account with an amount is either on exactly one line, or reported by exactly one of `annual-report.account-unmapped`, `annual-report.mapping-wrong-statement` and `annual-report.mapping-line-retired`; never both, never twice. `account-unmapped` is per column (its `column` argument): an unmapped account with an amount in both columns gets one error for each, which is intended, since each column's amount is missing from it; the other two describe the mapping, not a column, and come once |
| AR105 | Remapping an account between two `Mapped` lines with the same sign that are both operands, with the same coefficient, of one `Total` line leaves that total, and every total computed from it, unchanged (`T-AR`: `CASH` ↔ `RECEIVABLES` under `ASSETS`) |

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
- **Amounts in thousands** (Q6). Whole euros: E17.

## Open questions (with the author's recommendation)

| # | Question | Recommendation |
| --- | --- | --- |
| Q1 | **The taxonomy's licence.** xbrl.eesti.ee publishes the packages without a licence; the page says only that the materials belong to their author ("XBRL International"). The taxonomy is an annex of a Minister of Finance regulation (no. 99 of 13 Dec 2017), and legal acts are not protected by the Copyright Act (§5), but the package's own terms are not stated. Shipping the package in the product is not on CLAUDE.md's licence list. | Do **not** ship or commit the package. The product only writes the element names and the schema reference URL into the file. The QNames and Estonian labels in shipped code (the `EE-ANNUAL` definition) come from the statement schemes of the regulation, a legal act, not from copying the package's files. The conformance test fetches the package from its official URL into a local cache (pinned SHA-256). Villem asks RIK (or the ministry) for the terms before anything would package it (only needed for Q4). **needs Villem** for the question to RIK — **Decided (Villem, 14 Dec 2026): **ship the package**; it may be committed and shipped and is listed in the third-party notices.** — **Erratum (21 Dec 2026):** "without a licence" was wrong: the files state EUPL 1.1. The decision to ship stands, but the package is not committed until EUPL 1.1 is confirmed by name (E7) |
| Q2 | **Micro or small, and what each must contain.** The design doc says micro undertakings may submit the accounts only (RPS §14¹). Whether a small undertaking's file must also contain the cash flow and equity statements, or may leave them to the portal, is to be checked with RPS §14–§16 and RTJ 2. | Build micro and small on the same definition (the primary statements are the same schemes); verify the rule in increment B against the Accounting Act and record it as an erratum. The first filer is a micro undertaking — **Settled (21 Dec 2026), E8:** the balance sheet, the income statement and the notes are enough for both |
| Q3 | **Numeric notes and the cash flow statement.** The design doc's release-1 scope is "primary statements and the numeric notes we can compute"; the issue scopes the balance sheet and income statement. | Defer numeric notes and the cash flow statement to increment D after the first filing; a change to the design doc's release-1 scope line, so **needs Villem** (one line: "release 1: primary statements; numeric notes and cash flow in release 2") — **Decided (Villem, 14 Dec 2026): as recommended; design doc updated.** |
| Q4 | **Arelle at run time.** The design doc puts an Arelle sidecar before download. It is Python, needs the taxonomy at run time (Q1) and adds a container to `aspire run`. | Validate in tests (EE20) for these increments; the product checks structure in-process. Add the sidecar only if RIK refuses files that pass our tests. A change to a design doc decision, so **needs Villem** — **Decided (Villem, 14 Dec 2026): as recommended; design doc updated.** |
| Q5 | **Which taxonomy version applies**, the one in force at upload or the one of the fiscal year? | At upload (`on`, default today): the portal validates against the taxonomy it runs. Verify with RIK's help desk in increment B; if wrong, switch the version choice to the fiscal year's last day (a one-line change in `AnnualReportVersions`) — **Settled (21 Dec 2026), E8:** the rule stays; the fallback named here (the fiscal year's last day) would be wrong |
| Q6 | **Euros with cents or whole euros.** The portal's forms show whole euros; the taxonomy accepts decimals. Rounding leaves rounding differences between lines and totals. | Report cents (`decimals="2"`) so every total foots exactly. If the portal refuses or rounds badly, add rounding as an EE format option with a statutory rounding line, in an erratum — **Checked (21 Dec 2026):** the taxonomy sets no precision (`xbrli:monetaryItemType`); how the portal treats cents is unknown (E6) — **Changed (22 Dec 2026), E17:** the Estonian file has whole euros and still foots; the taxonomy has no element for a rounding line |
| Q7 | **Entity identifier scheme, schema reference URL, required context dimensions, media type and file extension** of a file the portal accepts. | Read them from the package and a file downloaded from the portal (*tõmba fail*) in increment B, and record them in this spec as an erratum before the format is written — **Partly settled (21 Dec 2026):** schema reference and dimensions E1, E5; scheme, media type and extension still unknown (E6) — **Given (22 Dec 2026), E15**, not yet proven by an accepted file |
| Q8 | **Name of the export.** The design doc's compliance table names `reporting.export-annual-xbrl`. Generating the file writes nothing, so it is a read here (`GET …/file`, `get_annual_report`), and the state change is `annual-report.record-filing`. | Keep the read; update the design doc's "Where it lands" cell to `get_annual_report` / `annual-report.record-filing` with this spec's approval (a wording change, `villem-approved`) |
| Q9 | **Should an agent be allowed to set the mapping?** | Yes (AR25): mapping is master data with version history and is checked at every read; recording a filing stays person-only |
| Q10 | **The 2990 default.** EE's year-end close credits 2990 *Aruandeaasta kasum*. Decision 7 maps 2990 to retained earnings, because before the year's own close it holds earlier years' undistributed results. | Keep. A company that transfers 2990 to 2900 by a journal after the owners' decision sees no difference in the report |
| Q11 | **Coverage: where the design doc departs.** The design doc blocks *activation* of a statutory statement until every account is mapped and raises a queue item ("map account 4120 to statement lines") for a new account. Here the definition is never activated by the company; coverage is checked at read time (decision 10) and only for accounts with amounts, and no queue item is raised. | Keep the read-time check for these increments (it is what blocks the file, and a zero account needs no mapping). Add the queue item later as a reactor on `account.created` if Villem wants it. A departure from the design doc, so listed here for Villem — **Decided (Villem, 14 Dec 2026): accepted; design doc updated.** |
| Q12 | **Comparatives: where the design doc departs.** The design doc brings the prior year in through migration ("comparative balances for the prior year", imported as comparative balances, not postings). Here a person or agent types the prior year's figures per statement line (decision 9). | Keep the entered record: there is no migration import of comparative balances yet, and per-line figures from last year's filed report are exactly what the comparatives must show. A comparative-balance import, when built, can fill the record. A departure from the design doc, so listed here for Villem — **Decided (Villem, 14 Dec 2026): accepted; design doc updated.** |

## Errata: the et-gaap 2026 package (#89, 21 Dec 2026)

What increment B needed from the package and from public official pages, checked before any code. Read from
`https://xbrl.eesti.ee/wp-content/uploads/2026/02/et-gaap_2026-01-01.zip` (2,496,715 bytes, SHA-256
`52a715e2d41fa1a701d961b89aab52512e90c56f4b57cfe170e759d737956aaa`). Paths below are inside the package. Proven with
Arelle 2.49.0 on files written by hand: the Givens EE file and a file with every line filled pass; the altered ones fail
as EE21 says.

- **E1. Schema reference and roles.** The package has no entry-point schema: no schema in it has a `linkbaseRef`, and
  it has no taxonomy-package metadata. All elements are in `et-gaap-cor_2026-01-01.xsd`, target namespace
  `http://xbrl.eesti.ee/taxonomy/et-gaap_2026-01-01/`, prefix `et-gaap`. The site serves the same bytes at namespace +
  file name (`http` redirects to `https`); that `http` address is the schema reference. It is derived from the
  namespace and the served location; no public page states what the portal writes (E6). The statements are
  `role-201000/*_StatementOfFinancialPosition_role-201010.xml` (*Bilanss, osaühing*; 201012 until E16) and
  `role-301000/*_IncomeStatementScheme1_role-301011.xml` (*Kasumiaruanne skeem 1*). The file does not name them: the
  person chooses the forms in the portal after the upload.
- **E2. Lines.** Every line of the table had a counterpart. 20 lines were missing and are added (+), none with a
  default mapping. The Estonian labels are now those of the Accounting Act's annexes 1 and 2 (*kohustised*, not
  *kohustused*). The English labels are our own and are not copied from the package's label file; where the two agree
  it is the ordinary accounting term. The package's English labels have typing errors ("Loan liablities", "Unregistred
  equity"), so no test compares our labels with it. `NONCURRENT_LIABILITIES` had 22 characters, over the limit of a
  line code (20): it is now `LT_LIABILITIES`. The "of which" items under receivables, inventories, subsidiaries and
  associates, payables and provisions are left out: they may be given in the notes instead (RPS §18(3²)), and leaving
  them out causes no calculation error.
- **E3. Signs.** The table's signs are right: costs are reported **negative**. In
  `cal_IncomeStatementScheme1_role-301011.xml` every element, costs included, has balance `credit` and weight +1.0
  into its total, and the Estonian guidance labels of the cost elements say to enter them with a minus
  (`IncomeTaxExpense` and `SignificantImpairmentOfCurrentAssets` have no such text; balance and weight are the same).
  With positive costs Arelle reports a calculation inconsistency. `TREASURY_SHARES` and `UNPAID_CAPITAL` are `credit`,
  +1.0 too: they reduce equity, so they are negative. On the balance sheet assets are `debit`, liabilities and equity
  `credit`, all +1.0.
- **E4. Totals.** Once the added lines are in them, our totals are the taxonomy's calculation relations exactly. The
  taxonomy has no relation for our two checks (`ASSETS = LIAB_EQUITY`; `YEAR_RESULT = PROFIT`, two different
  elements), so Arelle cannot find those errors: the definition's own checks must.
- **E5. No dimensions.** The two roles' definition linkbases hold no hypercube, and no hypercube elsewhere in the
  package covers the table's elements. Consolidated figures have elements of their own. `Members` stays empty on every
  line and no context has a scenario. **Nothing in the core slots has to change.**
- **E6. Not known: what the portal accepts.** The register's public help says only that a report can be uploaded as an
  "XBRL/XML" file. No public page found states the entity identifier scheme, the media type, the extension, whether
  the schema reference must be `http` or `https`, whether cents are accepted, or whether the calculation relations are
  checked at upload. **What settles it:** one file saved from the portal with *tõmba fail* by a person with access, or
  an answer from the register's help desk. **A possible third source, not tried:** the register's XML service lists a
  company's filed reports with links, XBRL files included where they exist (`arireg.ettevotjaDokumentideLoetelu_v1`,
  document type X; free of charge, but it needs the register's service user name and password). Such a file may differ
  from what the upload expects. Until the values are confirmed the shipped format refuses to write a file (EE12), so
  increment B can be merged before they are known. The conformance test does not detect a wrong scheme. **Since 22 Dec
  2026** the product owner's brief gives the values (E15); no file has been accepted with them yet.
- **E7. The package in the repository, and the conformance test** (replaces the fetching in decision 18 and Q1's
  recommendation).
  - *Where.* The unmodified zip goes under `tests/NewDay.Conformance.EE.Tests/` (`*.zip binary` in `.gitattributes`).
    **It is not committed before the product owner has confirmed EUPL 1.1 by name** (*Licence* below); until then the
    conformance project (EE20–EE22) stays out of `main`, and the rest of increment B does not wait for it. The test
    checks its SHA-256, unpacks it to a temporary folder and runs without network. There is no fetch script and no
    cache. The product does not need the package at run time, so the server image does not hold it.
  - *Linkbases must be loaded explicitly.* From the schema reference alone Arelle loads no linkbase, checks no
    calculation, and passes the altered file of EE21. The test therefore imports the calculation and definition
    linkbases of roles 201010 (E16) and 301011 (`--import`) and validates with `--calc c10`. Only those two roles:
    others, such as the final and liquidation balance sheets, sum the same elements differently and report false errors.
    The presentation linkbase only adds messages about the package itself (`preferredLabelMissing`).
  - *One copy of the core schema.* The served address must resolve to the unpacked files (they can be laid out under
    that address in Arelle's cache); if the schema is read from both places Arelle reports
    `xbrl:multipleTopLevelSchemasForNamespace`.
  - *Licence.* The files state their terms: "Licensed under the EUPL, Version 1.1", copyright Centre of Registers and
    Information Systems. Q1 assumed there was no licence. EUPL 1.1 is a copyleft licence and is not on CLAUDE.md's
    list, so the product owner confirms it by name. Recommendation: confirm, for the unmodified package in the test
    project only, with the licence text beside it. `THIRD-PARTY-NOTICES.md` is generated from what the images hold and
    its tool refuses licences off the list, so the entry (source, version, SHA-256, licence) needs a small separate
    section in that tool, which is part of increment B.
- **E8. The law (Q2, Q5).** Accounting Act (RPS) in the wording RT I, 10.07.2025, 3; the wordings already published
  for January 2027 leave §14 and §15 as they are.
  - *Contents.* The annual accounts of a micro or a small undertaking are at least the balance sheet, the income
    statement and the notes (§15(2¹)); cash flow and changes in equity are voluntary for both. A micro undertaking may
    leave out the management report (§14(1¹)), a small one may not. The notes a small one must give are in §21(3), a
    micro one's in §21(4).
  - *One balance sheet.* The shorter micro form (role 201014) may be used only for periods beginning no later than 1
    Jan 2024 (the package's change note; its element list says 31 Dec 2023), so a micro undertaking's 2026 report has
    the same balance sheet as a small one's (role 201010, E16).
  - *Version.* Regulation no. 99, §6(4) (RT I, 05.09.2025, 11): the 2026 taxonomy applies to reporting periods
    **beginning in 2025 or later**. The wording in force from 1 Jan 2027 (RT I, 22.12.2026, 13) keeps this and only
    renames the publisher (*Riigi Digikeskus*). A 2026 report filed in 2027 therefore uses et-gaap 2026, which
    decision 11's rule picks. The format refuses a year that starts before 2025 (EE13). Choosing by the fiscal year's
    last day would be wrong: a 2025 report would find no version. Recommendation: keep the rule; when a second version
    is added, give a version the first period start it applies to and choose by that. Whether the portal takes an
    older taxonomy is unknown.
- **E9. 1350 with a credit balance.** The recommendation stands and is workable: a negative
  `ShortTermReceivablesAndPrepayments` is valid, but the taxonomy has tax liabilities under
  `ShortTermPayablesAndPrepayments`, so tax owed belongs there. The company remaps 1350 to `ST_PAYABLES` (EE10). The
  mapping holds for both columns; if 1350 changes sign between the years, one column is on the wrong side. A split by
  sign stays a possible later erratum to the core.
- **E10. Private limited companies only.** A public limited company (*aktsiaselts*) uses role 201032 with other
  elements for share capital, unregistered capital and treasury shares (`IssuedCapital2`, `UnregisteredEquity2`,
  `TreasuryShares2`). `EE-ANNUAL` is for an *osaühing* and its label says so; an *aktsiaselts* or any other legal form
  is not covered. A second definition can follow when a company needs it.
- **E11. Design doc sentences to correct** (not changed here).
  - *Documents, reporting, migration → XBRL annual report*: "Legal basis" links the wording RT I, 11.03.2025, 7; the
    one in force is RT I, 05.09.2025, 11, and from 1 Jan 2027 RT I, 22.12.2026, 13. "Its source and terms as
    published": the terms are EUPL 1.1 (E7).
  - *Estonian compliance → Annual report*: "RPS §14, §14¹" should read "§14(1¹), §14¹" (the exemption; the taxonomy);
    `reporting.export-annual-xbrl` is already listed under Q8.
- **E12. Exchange differences belong to operating profit.** The table had 3510, 3520, 4510 and 4520 in `OTHER_FINANCE`.
  - *The rule.* RTJ 2 puts the net exchange gain on receivables from customers and payables to suppliers in *Muud
    äritulud*, a net loss in *Muud ärikulud*; differences on loans and other financing or investing items go to *Muud
    finantstulud ja -kulud* (its description of scheme 1). For 2026 the wording in RT I, 19.02.2025, 12, annex 2
    applies. The one in force since 1 Sep 2026 (RT I, 24.07.2026, 6) is for periods beginning in 2027 or later (§2(9))
    and says the same.
  - *What the accounts collect.* 3510 and 4510: the realised difference when customer and vendor items are settled.
    3520 and 4520: the period-end revaluation of open customer and vendor invoices and credit memos. Nothing revalues
    bank accounts, unapplied payments or loans, so no such difference arrives there by itself. A difference on a loan
    is posted by journal to 3500 or 4500; if a company books loans as vendor invoices, their differences land in these
    accounts and have to be moved.
  - *The default.* 3510 and 3520 feed `OTHER_INCOME`, 4510 and 4520 `OTHER_EXPENSES`. That shows gains and losses
    separately, while RTJ 2 (§29(c)) shows exchange differences net. For the net figure the company maps all four
    accounts to one line: `OTHER_INCOME` after a net gain, `OTHER_EXPENSES` after a net loss (EE11). Operating profit
    is the same either way. The mapping holds for both columns, so if the net changes sign between the years one
    column is on the other line, as in E9.

- **E13. Details the spec left open** (22 Dec 2026).
  - `EE-ANNUAL` is offered to a company whose country is Estonia, whether or not the country pack is applied, as KMD is.
  - `{yyyy}` in the file name is the calendar year in which the fiscal year ends.
  - An empty or blank registry code counts as missing (rule `registry-code-required`); any other invalid one has the
    rule `registry-code-valid`. Spaces around a valid code are ignored, and it is written without them.
  - `missing` in `format-unconfirmed` is separated by a comma and a space.
  - The file states amounts in EUR. Before the portal's values are filled in, the format must refuse a company whose
    base currency is not EUR (#822): E14.

## Errata: the file's currency and values (#822, 22 Dec 2026)

What #822 and the product owner's brief for the portal's values change. **No file from New Day has been uploaded to the
register's portal, so none has been accepted by it.** The first three values of E15 rest on the brief alone. What is
said here about the taxonomy, the law and XBRL was read on 22 Dec 2026 from the official sources linked, and checked
with Arelle 2.49.0. E14 comes before E15 in the code too: with the values and without the currency check, a company with
other books would get a wrong file.

- **E14. The base currency (#822).** The writer states every amount in EUR, and `company.create` accepts another base
  currency for an Estonian company, whose figures would then be declared as euros.
  - *Core.* The format's input carries the company's base currency, in the read, the download and the filing alike. The
    core passes it on and does not judge it (AR80).
  - *Estonia.* `ee-xbrl` writes a file for EUR only and otherwise gives `localization.ee.annual-report-currency-not-eur`
    (EE17, EE18). The statements are still shown, in the company's currency. Texts:
    "The annual report file is in euros, but the company keeps its books in {currency}." /
    "Majandusaasta aruande fail on eurodes, kuid ettevõtte arvestusvaluuta on {currency}."; next step: "Convert the
    figures to euros and enter them by hand in the e-Business Register's portal." / "Arvuta arvud eurodesse ümber ja
    sisesta need käsitsi e-äriregistri portaalis."
  - *Why it does not convert.* The annual accounts are in the official currency of Estonia
    ([RPS §15(5)](https://www.riigiteataja.ee/akt/110072025003)). A company with other books translates assets and
    liabilities at the closing rate and income and costs at the rates of their dates, and shows the difference in the
    statement of comprehensive income ([RTJ 1](https://www.riigiteataja.ee/akt/119022025012), annex 1, points 90–91).
    New Day does none of that.
  - *Left as it is.* The core writer's unit is `EUR` for every format. A format that writes another currency will need
    the unit in `XbrlInstance`; none does today.
- **E15. The values of the portal's file.** They replace "not known" in E6 and Q7.

  | Value | Set to | Source |
  | --- | --- | --- |
  | Entity identifier scheme | `http://xbrl.eesti.ee/estonian_commercial_register` | the brief |
  | File extension | `xbrl` | the brief |
  | Precision | `decimals="0"`, whole euros (E17) | the brief |
  | Dimensions | none | the brief; as E5 found in the package |
  | Statement forms | roles 201010 (E16) and 301011 | the brief; both are in the package. The file does not name them (E1) |
  | Media type | `application/xml` | our own choice: the brief gives none. It is only the header of our download (AR53); the portal gets a file from the person's disk |

  - *No public source for the first three.* None of these states them: the
    [package](https://xbrl.eesti.ee/wp-content/uploads/2026/02/et-gaap_2026-01-01.zip), its
    [element list](https://xbrl.eesti.ee/wp-content/uploads/2026/02/Taksonoomia-2026-01-01.xlsx), its
    [change note](https://xbrl.eesti.ee/wp-content/uploads/2026/02/muudatused-2026.txt), the pages of xbrl.eesti.ee and
    [regulation no. 99](https://www.riigiteataja.ee/akt/105092025011). According to #89 they come from a report
    downloaded from the register; the author of this erratum has not seen it.
  - *When it is settled.* When the register has accepted a report made from a file of ours. If it refuses one, the
    values are corrected in an erratum; until then the shipped module can pass null again, which stops the file (EE12).
- **E16. Balance sheet role 201010 instead of 201012.** Compared in the pinned package (`role-201000/`):

  | | 201010 *Bilanss, osaühing* | 201012 *Bilanss, osaühing, väikeettevõtja* |
  | --- | --- | --- |
  | Elements, in presentation order | 48: 38 with an amount, 10 headings | the same 48 in the same order, and 37 "of which" items under 8 of them |
  | Calculation relations | 36, all with weight +1 | the same 36, and 37 for the "of which" items |
  | Dimensions | none | none |
  | Offered to (element list, an *osaühing*) | micro, small, medium-sized and large | micro and small |

  - *Our file.* The 38 elements with an amount of 201010 are exactly our balance sheet lines, in our order, and its 36
    relations are exactly our totals. A file names no role, so **no fact differs between the two**, and EE23's file
    passes with the linkbases of either.
  - *Why 201010 fits.* The two forms differ only in the "of which" items, which E2 leaves to the notes. A micro or small
    undertaking may give them there instead of on the balance sheet, a medium-sized or large one must
    ([RPS §18(3²) and (3³)](https://www.riigiteataja.ee/akt/110072025003)). 201010 is the form without them.
  - *What changes.* The conformance test loads 201010 (E7), and the person picks the form *Bilanss, osaühing* in the
    portal. No line, element, formula or default changes.
- **E17. Whole euros.** `decimals="0"` does not agree with decision 15 and Q6, by which the file has cents.
  - *Why cents, or rounding each amount, will not do.* `decimals="0"` says that a value is correct to the euro, and the
    calculation check rounds every value to its `decimals` before it adds them up
    ([XBRL 2.1][xbrl21] §4.6.5, §5.2.5.2). For the example below Arelle reports one inconsistency when the cents stay
    and three when every amount is rounded by itself (2140 + 900 is not 3041).
  - *The rule.* The statements, the checks and explain stay in cents, on the page and in `get_annual_report`; only the
    file has whole euros. The format rounds each column by itself, from the top down:
    1. `ASSETS` and `LIAB_EQUITY` are rounded to the nearest euro, half a euro away from zero (as amounts are elsewhere
       in New Day).
    2. The whole amount of a total is shared out over its operands. Each operand is first rounded down (900.45 to 900,
       −79.40 to −80); the euros still missing go, one each, to the operands that lost the largest part, the earlier
       line first when two lost the same. Then the same is done for every operand that is itself a total.
    3. `PROFIT` takes the whole amount of `YEAR_RESULT`, and step 2 goes through the income statement.
  - *What holds in the file.* Every total is exactly the sum of its operands, and `ASSETS` = `LIAB_EQUITY` and
    `YEAR_RESULT` = `PROFIT`. Every figure is less than one euro from its exact amount, and an amount without cents does
    not change: a share capital of 2500.00 is 2500 (EE27).
  - *What to accept.* A figure can be the euro next to the nearest one: 900.45 is 901 in the 2026 file and 900 in the
    2027 file (EE24). No rule can keep every figure at its nearest euro and also make the totals add up. The figures in
    the file can therefore differ from the page by less than one euro, which the notice says (E18).
  - *Example* (Givens EE with cents, EE23):

    | Line | Exact | File | Line | Exact | File |
    | --- | --- | --- | --- | --- | --- |
    | `CASH` | 1519.80 | 1520 | `EQUITY` | 2820.05 | 2820 |
    | `ST_RECEIVABLES` | 620.25 | 620 | `LIAB_EQUITY` | 3040.50 | 3041 |
    | `CURRENT_ASSETS` | 2140.05 | 2140 | `REVENUE` | 500.20 | 500 |
    | `PPE` | 900.45 | 901 | `MATERIALS` | −100.40 | −100 |
    | `NONCURRENT_ASSETS` | 900.45 | 901 | `OTHER_OPEX` | −79.40 | −80 |
    | `ASSETS` | 3040.50 | 3041 | `OPERATING_PROFIT` | 320.40 | 320 |
    | `ST_PAYABLES`, `CURRENT_LIABILITIES`, `LIABILITIES` | 220.45 | 221 | `OTHER_FINANCE` | −0.35 | 0, not written |
    | `ISSUED_CAPITAL` | 2500.00 | 2500 | `PROFIT_BEFORE_TAX` | 320.05 | 320 |
    | `YEAR_RESULT` | 320.05 | 320 | `PROFIT` | 320.05 | 320 |

  - *Considered and not chosen.* Rounding the lines and adding them up again: here the balance sheet would have 3040 on
    one side and 3041 on the other, which Arelle does not see (E4), and a total could be several euros off. Starting
    from the profit: it can change an amount without cents, such as the share capital. A rounding line (Q6): the
    taxonomy has no element for it. Cents with `decimals="2"`: they pass the check, but they are not what the brief
    gives; if the register refuses whole euros, going back is a small change.
  - *In the core.* `XbrlInstance` states the number of decimals for all its facts. The writer writes that many digits
    and refuses an amount that has more; it never rounds (AR81). The rounding rule is the Estonian format's own.
- **E18. The notice.** Wherever the file can be downloaded, the page says that the register's acceptance is not proven,
  in English and in Estonian (AR74).
  - *How.* The format gives a warning with every answer and the read adds it after its own (AR82, EE28), so REST, MCP
    and the page have the same text and the web names no country. It comes also when there is no file: a file filed
    earlier can be downloaded from the same page.
  - *On the page.* *Download* stands above the tabs, but the page shows a report's warnings on the *Statements* tab only.
    The notice must be visible on every tab that offers a file.
  - *Texts* of `localization.ee.annual-report-acceptance-unproven`: "It has not been proven yet that the e-Business
    Register accepts this file." / "Ei ole veel tõendatud, et e-äriregister selle faili vastu võtab."; next step: "After
    the upload, compare the portal's figures with this report before signing: the file has whole euros, so a figure can
    differ by less than one euro. If the portal refuses the file, enter the figures by hand." / "Pärast üleslaadimist
    võrdle enne allkirjastamist portaali arve selle aruandega: fail on täiseurodes, seega võib arv erineda vähem kui ühe
    euro võrra. Kui portaal faili ei võta, sisesta arvud käsitsi."
  - *When it goes.* An erratum removes it when E15 is settled.
- **E19. Tests written before this erratum that change.** No other test changes; T-AR and AR50's golden file stay.
  - EE12: the refusal is tested on a format built without values; the route test of the shipped modules now expects the
    file (EE19).
  - EE3, EE15, EE22 and the property test over the EE chart (AR100–AR102): the amounts expected in the file are whole
    euros. The amounts expected on the statements stay.
  - EE2, EE5 and EE9: the warnings expected have one more, E18's.
  - EE20–EE22: Arelle loads the linkbases of role 201010.
  - The format input that the tests build by hand carries EUR.

[xbrl21]: https://www.xbrl.org/Specification/XBRL-2.1/REC-2003-12-31/XBRL-2.1-REC-2003-12-31+corrected-errata-2013-02-20.html

## Errata, 22 Dec 2026 (review of increment C)

- **Reads.** A filing in `list_annual_reports` also has its `definition`; the latest filing of a definition is the one
  with the highest number, whatever its date. The preview's `Total` lines have their `formula`, and the preview has the
  version's `checks` (code, left, right), from which the browser computes AR64.
- **`annual-report.format-invalid`** is also the answer when the format gives neither a file nor an error (`reason`).
- **A definition whose totals cannot be computed gives no report** (decision 2), in the read, the file and the filing.
  Field `statements[i].lines[j].formula`, args `definition`, `line`, `formula`, no suggestion:
  `annual-report.formula-invalid` (rule `formula-valid`): division, a function other than `sum`, text that is no formula, or
  a line the statement does not have; `annual-report.formula-circular` (rule `formula-acyclic`): a total that needs itself.
  Every shipped definition passes.
- **AR62.** The page hashes the bytes it downloads. When they are not the file of the report shown, it saves nothing,
  says that the report has changed and reads it again.
- **AR63.** The prior amounts are headed by the books' prior fiscal year; no such year, no prior column.
- **AR65.** The dialog also names the fiscal year and the report form. The person must tick *I uploaded this file to the
  registry's portal* (unticked each time the dialog opens) before *Record*. When no file with this hash was downloaded on
  the page in this session, the dialog warns; it does not block.
- **AR73.** Estonian messages have no English words: the column and the account's category are shown in words
  (`[ArgText]`). A definition's check has no label, so the page names it by the two lines it compares.

## Errata to other specs

- `docs/specs/slice-4/reporting.md` and `docs/system/components/Modules.Reporting.md`: Reporting gains the annual
  report (this spec), three slots, two records, one event stream and the scope `annual-report.file`
  (*Annual reports* / *Majandusaasta aruanded*, increment C).
- `src/NewDay.Host/Identity/ScopeCatalog.cs`: `reporting.admin` lists `annual-report.set-mapping` and
  `annual-report.set-comparatives` (increment A); a new scope `annual-report.file` (increment C).
- `docs/system/architecture.md`: the slot table and the decision rules list gain the three slots
  (`reporting.annual-report-line` as a decision rule).
- `docs/system/components/Localization.EE.md`: the `EE-ANNUAL` definition, the `ee-xbrl` format and their checks.
- `docs/specs/slice-4/month-end.md`, decision 12, says that 3510, 3520, 4510 and 4520 sit in financial income and
  expense. In the annual report they are operating items (E12).
