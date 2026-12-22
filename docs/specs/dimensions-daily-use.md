# Dimensions in daily use: default dimensions, corrections by reclass, any dimension in reports (#404, #411)

**Goal.** A company that analyses its results by a dimension (a department, a business line) can rely on it every day.
Default dimensions on customers, vendors, items and accounts fill the lines of documents, bank postings, journals and
orders, so nobody types the same value on every line. A line posted with a wrong or missing value is corrected by a
*dimension correction*: a zero-net reclass entry on the same account that names the line it corrects. The posted entry
is never touched. Dimensions and their values can be listed, looked up and picked. The G/L and the reports filter by any
dimension, show it as a column, and split a report's columns by its values ("P&L per business line"). A dimension that
becomes global later shows its value on lines posted before, and the ledger stays as it is. `dimension.set-global`
takes only the slots that change (#411).

The case behind #404: a company wants every line of one customer and nine vendors in business line `LINE` = `SIDE`.
Today each line needs the value typed by hand, and a posted line cannot be corrected. The month was fixed with reclass
journals typed by hand.

**Status.** Draft by the spec agent for the orchestrator, 22 Dec 2026. Decisions marked [orchestrator] are the
orchestrator's; they are logged on #194 when this spec merges. Villem's questions are at the end. This spec amends
approved specs and one ADR (*Amends*).

**Issues.** #404 (dimensions in daily use), #411 (`dimension.set-global`: schema and handler disagree). Related: #549
(replaceable rules, ADR 0041), #578 (API/MCP parity), #95 (standard reports; its spec leaves the dimension columns to
this one).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
rows, what the person sees, or a typed error (`code`, `field`). Every command scenario is also simulated: simulate
returns the same events and entries and writes nothing. Labels are given en / et. Ids: GS (global slots), DR (reads),
DF (defaults), DL (lines), VP (value postings), DC (corrections), DX (reversing a correction), DP (reports and the
projection), DW (web).

**Givens** (every scenario unless it says otherwise):

- Company "Demo OÜ", base currency EUR, the Estonian pack at the version that creates series `DC` (increment I10).
  November and December 2026 are open periods.
- Accounts of the pack: 1020 bank, 1200 receivables, 1310 input VAT, 2100 payables, 2410 VAT payable (1200, 1310, 2100
  and 2410 are control accounts: `LedgerRules.ControlAccounts`), 3000 revenue, 3100 other operating income, 4000 goods,
  materials and services, 4100 operating expenses. Ledger amounts: debit positive, credit negative.
- Dimensions: `DEPT` "Department" with values `SALES` "Sales" and `ADMIN` "Administration"; `LINE` "Business line"
  with values `MAIN` "Main business" and `SIDE` "Side business". Global dimension 1 is `DEPT`; slots 2–4 are empty.
- Customers A and B (ids `cA`, `cB`; posting group DOMESTIC, VAT treatment domestic), vendor V (id `vV`, DOMESTIC), item
  `ITEM-1` (product group GOODS). Tax category STANDARD, 24%. The posting setup gives revenue 3000 and purchases 4000
  for DOMESTIC × SERVICES.
- `s(…)` is the dimension set id of the values in brackets (`DimensionSets.IdOf`, ADR 0005 item 6); `s()` = 0.
- **Invoice A1** = `sales.post-invoice` customer A, posting date 10 Nov 2026, one line "Consulting", quantity 1, unit
  price 1,000.00, product group SERVICES, tax STANDARD, the line's dimensions as the scenario says. Number SI-1, entry
  sequence `e1`: line 0 = 1200 +1,240.00 (party customer A, no dimensions); line 1 = 3000 −1,000.00 (the resolved
  dimensions); line 2 = 2410 −240.00 (no dimensions).
- **Invoice V1** = `purchase.post-invoice` vendor V, posting date 20 Nov 2026, one line 300.00, SERVICES, STANDARD.
  Number PI-1, entry `e2`: line 0 = 2100 −372.00 (party vendor V); line 1 = 4000 +300.00 (the resolved dimensions);
  line 2 = 1310 +72.00.

## What exists today

- **Dimensions and values** (Finance): `dimension.create`, `dimension.create-value` and their events
  (`src/NewDay.Modules.Finance/DimensionSetup.cs`, `DimensionHandlers.cs`). No rename, block or delete
  (`docs/system/components/Modules.Finance.md`, known limits).
- **Global slots.** `dimension.set-global` (`SetGlobalDimensions(CommandId, Global1..Global4)`, all `string?`, reason
  required, scope `setup.admin` through `dimension.*`) emits `dimension.global-set` with the four slots. The handler
  (`DimensionHandlers.cs` 54–92) skips null slots, refuses an unknown dimension (`dimension.not-found` on `global{n}`)
  or a dimension in two slots (`dimension.global-duplicate`, rule `global-dimension-once`), and saves nothing when
  nothing changes.
- **Dimension sets.** A line's values are one canonical sorted list; its id is the first 63 bits of SHA-256 (ADR 0005
  item 6). The first use registers it (`dimension.set-registered`). `DimensionSets.Resolve` (`DimensionSets.cs` 49–105)
  checks the values (`dimension.not-found`, `dimension.value-not-found`, `dimension.set-duplicate-dimension`). It fills
  the four slot columns from the global setup *as it is when the line posts*, so a line keeps the slot values of its
  day after a remap (month-end G18, year-end YE15a).
- **The ledger.** `JournalLine` carries `Dimensions(Global1..Global4, DimensionSetId)`
  (`src/NewDay.Kernel.Abstractions/Posting.cs`). `journal_line` stores `global_dim_1..4` and `dimension_set_id`
  (`src/NewDay.Kernel/Postgres/KernelSchema.cs` 141–145). It is append-only, enforced by triggers.
- **The balance projection** `account_period_balance` is keyed by company, account, month, the four slots and
  `closing` (`KernelSchema.cs` 414–420, 527), not by `dimension_set_id` (ADR 0029; balance-projection open question
  3). The design doc decided the opposite: "The balance projection's grain is company × ledger × account × fiscal month ×
  dimension_set_id … The four global dimensions are columns on it" (`docs/design/documents-reporting-migration.md`).
- **Where lines get dimensions.** Only from the line's own `dimensions` member: sales lines
  (`src/NewDay.Modules.Sales/SalesDocuments.cs` 40, resolved in `SalesLineChecks.cs` 51), purchase lines
  (`src/NewDay.Modules.Purchasing/PurchaseDocuments.cs` 27), general and recurring journal lines
  (`src/NewDay.Modules.Ledger/Journals.cs` 16), bank posting contra lines (`src/NewDay.Modules.Banking/BankPostings.cs`
  30), order lines (`src/NewDay.Modules.Orders/SalesOrderCommands.cs` 58, `OrderCommands.cs` 124), stock document
  offset lines (`src/NewDay.Modules.Inventory/InventoryCommands.cs` 296, 337, 465), projects (`Projects.cs`, a project's
  own list), contracts, manufacturing, CRM quotes. Receivables, payables, tax, bank and inventory lines carry none by
  design (Modules.Sales.md, Modules.Purchasing.md, bank-web BW12). A credit memo of an invoice takes the invoice lines'
  dimensions. **No master record has default dimensions.**
- **Corrections.** None. `journal.reverse` reverses a whole general journal (keeping its dimensions, G18), and documents
  are credited. A wrong dimension on an invoice line can only be fixed by a reclass journal typed by hand.
- **Reads.** No dimension list, record, value list or lookup (`FinanceReadViews.cs`). Report and G/L filters take
  `dimension=CODE:VALUE` (`src/NewDay.Modules.Reporting/ReportingEndpoints.cs`, `RunReportQuery`, `GlDetailQuery`) and
  report definitions take a `DimensionFilter` per row and column (`ReportDefinitions.cs` 86–91). All of them are
  **global dimensions only**: `ReportService` maps the filter to today's slot, and a non-global dimension is refused
  `report.dimension-not-global` (reporting decision 9: "dimension sets come with the projection"; R13, R28). G/L detail
  lines (`GlDetailLine`) and an account's journal lines (`AccountJournalLineRow`, `AccountReads.cs`) carry no
  dimensions.
- **Web.** Line grids do not edit a list inside a line: `lines[].dimensions` is kept as `nested` and never shown
  (`web/src/api/adapt.ts` 385–390; `realContracts.test.ts` "Slice 1 grid cannot edit a list inside a list"). Nobody can
  set a line's dimensions from the web today. A top-level list (a project's dimensions) shows as a plain grid. The
  general journal record shows a line's dimensions as text `DEPT=SALES` (GJU20). The reports page takes `dimension`
  from the address only, with no picker (RN19). Lookup filters (`lookupFilter`, `web/src/views/lookupFilter.ts`) read
  top-level fields only. The design doc's widget catalog has a "dimension set" editor (`architecture.md`, widgets).
- **#411.** The issue (10 Dec) reports `contract.invalid-payload` "global2 is required" for a payload with only
  `global1`, while the schema it read typed global2–4 as `["string","null"]`. At ae329ee, `contracts/openapi.json`,
  `contracts/mcp-tools.json` and `contracts/ui-metadata.json` all list the four members as **required** (nullable),
  as `CommandReader` does. Schema and reader agree; "nullable" was read as "optional". The real defect is the one the
  issue describes: to change one slot a caller must restate the other three, and a caller that leaves one out is
  refused.

## Decisions

### #411

1. **[orchestrator] The four slots become optional change members: left out keeps the slot, null clears it, a code
   sets it.** `Global1..Global4` become `Optional<string?>?`, the house convention of change commands
   (`customer.update`). They are generated as not required, with `x-null-clears: true` and the description "Left out,
   the stored value is kept; null clears it." UI metadata says `required: false, nullClears: true`. The handler merges
   the given slots into the stored ones, then checks as today (unknown dimension, a dimension in two slots). Why not
   "left out means no global dimension" (the issue's first option): a partial payload would silently empty slots,
   and every report filtered by that dimension would change. Why not "required" (its second option): that is today's
   contract, and it makes a caller restate three slots to change one. A contract test pins that OpenAPI, the MCP tool,
   UI metadata and the reader agree (GS7). `dimension.global-set` is unchanged: it carries the four slots after the
   change.

### Default dimensions

2. **[orchestrator] Defaults belong to finance, keyed by subject.** One command, `dimension.set-defaults`, sets the
   whole list of default dimensions of one *subject*: an account, a customer, a vendor or an item (`subjectKind`,
   `subjectId` = the id its record read takes: account number, customer id, vendor id, item number). Each default is
   (dimension, value or none, value posting). The list replaces the stored one; an empty list clears it. It is stored
   on stream `finance.dimension-defaults/{company}:{kind}:{id}` and has a version and a history (design rule 4). Why one
   finance command, not a member on four modules' create and update commands: one place checks the values and the
   value postings for every kind, a later kind (project, bank account, employee) needs no change to its module's
   commands, and it is how Business Central keeps them (one Default Dimension table keyed by table and number). The
   owning modules check that the subject exists. The finance handler checks accounts; Sales (customer), Purchasing
   (vendor) and Inventory (item) register a validator on `dimension.set-defaults` for their kind (`customer.not-found`
   …, field `subjectId`). Finance stores subject ids only, never names, so erasing a person's data does not reach it.
3. **[orchestrator] Setting defaults is setup.** The command falls under `dimension.*` (scope `setup.admin`), like the
   dimensions themselves. It is not person-only (an agent may set up the nine vendors of the case), and no reason is
   required (master data, like `customer.update`). Each subject's record shows its defaults and offers the command
   (decision 21), so nobody needs the finance pages to change them.
4. **[orchestrator] Value posting as in Business Central: none, code mandatory, same code, no code.** *None* fills the
   value and checks nothing. *Code mandatory* requires some value of the dimension; a default value is optional and
   fills the line when it has none. *Same code* requires exactly the default value, which is required. *No code*
   forbids any value of the dimension, so it takes no value. The design doc already decides "Mandatory-dimension
   rules are validators" (architecture, Decisions: Dimensions).

### Lines get their dimensions

5. **[orchestrator] The line's own values win per dimension; defaults fill the dimensions the line does not name.** A
   line's `dimensions` member stays what it is; `null` and `[]` mean the same (no values of its own). A value the line
   gives for a dimension is kept. A dimension it does not name is filled from the defaults. A line cannot suppress one
   default without giving another value (*Known limits*): business lines and departments always have *some* right
   value. Why merge and not replace: an agent that sets the department on an invoice line would otherwise lose the
   customer's business line, and the per-line analysis the defaults exist for would be wrong without anyone noticing.
6. **[orchestrator] Built-in priority: the party (customer or vendor), then the item, then the account.** Each line
   has at most one subject of each kind, so two defaults of the same rank never compete. Who the business is with
   decides most analyses (a customer's business line, a vendor's cost centre). An account's default is the most
   generic, so it comes last. *Same code* defaults are filled before the others, in
   the same order. A *no code* default from any subject keeps that dimension unfilled. With these two rules, two
   subjects of one line conflict only when their rules cannot both hold (two different *same code* values; *same
   code* and *no code*). Then the posting is refused (VP5). A company that wants another order replaces the rule
   (decision 23).
7. **[orchestrator] Where defaults apply in this change, and from which subjects:**

   | Command | Lines | Subjects, in priority order |
   |---|---|---|
   | `journal.post`, `journal.post-recurring` | every line | account |
   | `bank-entry.post-to-account` | the contra lines | the command's customer or vendor; account |
   | `sales.post-invoice`, `sales.post-standalone-credit-memo` | the revenue lines | customer; the line's revenue account |
   | `purchase.post-invoice`, `purchase.post-standalone-credit-memo` | the expense lines | vendor; the line's account |
   | `sales.create-order`, `sales.change-order` | the order lines (stored on the order) | customer; item |
   | `purchase.create-order`, `purchase.change-order` | the order lines (stored on the order) | vendor; item |

   Defaults apply once, where a line's values are first resolved. A line that comes from an earlier line keeps that
   line's dimensions and gets no defaults again: a credit memo of an invoice, a shipment, receipt or invoice line from
   an order line, a reversal. A recurring journal template keeps the values it was given; defaults fill its lines when
   they post. Lines that carry no dimensions by design (receivables, payables, tax, bank, inventory valuation) stay
   without. The other families (stock documents, projects, contracts, manufacturing, quotes) keep their own values
   only: *Not in this change*.
8. **[orchestrator] One finance helper does it for every family:** `LineDimensions.Resolve`. It reads the subjects'
   defaults, asks the rule (decision 23), resolves the set as today (`DimensionSets.Resolve`: slots from today's global
   setup), then checks the value postings (decision 9). The callers that call `DimensionSets.Resolve` for these
   families call it instead. The defaults it reads are recorded reads: a `dimension.set-defaults` that commits between a
   posting's phases reruns the posting (K7).
9. **[orchestrator] Value postings are validators on the final set, after any rule provider.** For each subject of the
   line and each of its defaults with a value posting: *code mandatory* needs the dimension in the set; *same code*
   needs the dimension with that value; *no code* needs the dimension absent. A breach refuses the command on the line's
   `dimensions` field. A bound provider cannot get round them: they are the company's own controls, changed through
   `dimension.set-defaults`. They are not retroactive (VP9). They check only lines that go through `LineDimensions`, so
   a value posting on an account that only takes lines without dimensions (receivables, VAT) has no effect (VP8,
   *Known limits*).

### Corrections

10. **[orchestrator] A dimension correction is a zero-net reclass of the corrected line, never an edit.**
    `journal.correct-dimensions` takes a list of posted lines (entry sequence and line index, the ids explain and the
    account's lines use) with the full new values of each. For each line it posts two lines on the line's account. The
    first takes the line's *current* dimensions exactly as stored (the four slot values and the set id) with the
    opposite amount. The second takes the new dimensions with the line's amount. Both keep its ledger, tax date and
    earlier-sale mark; the source amount is negated on the first line and kept on the second. Every account, party and
    ledger balance stays as it was, because each pair nets to zero on one account. The analysis moves from the old set
    to the new one. The posted entry's rows are never updated or deleted (the append-only triggers would refuse it). The
    correction is an entry of its own, with its own number (`DC-n`) and kind `ledger.dimension-correction`, and its
    event names every line it corrects. Why not rewrite `global_dim_*` or `dimension_set_id` in place, as Business
    Central's "Correct Dimensions" does: posted entries are immutable (design rule 4). Why not reverse the whole entry
    and post it again: that would touch receivables, tax and the party's open items, which have nothing to do with the
    analysis.
11. **[orchestrator] The current dimensions of a posted line** are the new dimensions of its last correction that has
    not been reversed, else the dimensions it was posted with. They are kept on stream
    `ledger.line-dimensions/{company}:{sequence}:{line}`. Reading that stream serialises two corrections of the same
    line: the second reruns and reverses what the first posted (DC17). The first line of a correction copies the current
    dimensions verbatim, never rebuilt from today's global setup. So a correction always cancels exactly what the
    projection holds, also after a remap (DC6).
12. **[orchestrator] Which lines can be corrected: the lines a general journal could have posted.** The line's account
    allows direct posting and is not a control account. The line names no party, stock or cost object. Its entry is
    not a closing entry, and not a correction or the reversal of one (correct the source line again instead: DC11).
    Lines of receivables, payables, VAT, inventory and WIP have subledgers whose per-dimension analysis this change
    does not cover. A correction of such a line would show up as two extra lines in a customer's statement or an
    item's value. A blocked account can be corrected: the correction changes no balance.
13. **[orchestrator] Posting date.** Left out, each corrected line's own posting date. The command then posts one
    entry per date, all under the one number. Given, every line of the command posts on that date, in one entry. The
    ordinary posting checks apply: a closed period is refused (`period.closed`, whose next step names the first open
    date), and a soft-closed one follows its list of commands. This follows the design doc's "Correcting a closed
    period: the G/L reversal posts in the first open period and is linked to the original": the analysis of the closed
    period stays as it was, and the open period carries the move. The form says so.
14. **[orchestrator] The new values are exactly what the command says.** No defaults are merged; an empty list
    removes every value. They are checked like any line's values (dimensions and values exist, one value per
    dimension) and against the *account's* value postings. A line whose new set equals its current set is refused,
    so the person sees the line was already right.
15. **[orchestrator] Persons only, reason required, ledger scope.** Like `journal.post`, the correction and its
    reversal refuse agents with `journal.person-only` (rule `journal-by-a-person`). An agent prepares and simulates
    them; a person posts them. This is Villem's question Q1. The commands are named `journal.*`, so scope `ledger.post`
    covers them (`ScopeCatalog.cs` 256–257).
16. **[orchestrator] Its own number series, `DC`.** `LedgerNumberSeries.DimensionCorrection = "DC"` (document kind
    `ledger.dimension-correction`) is defined in the ledger module like `GJ` and `RV`. The Estonian pack creates it in
    its next version, and companies get it through the pack update. Without it, the command is refused
    `kernel.unknown-number-series`. Why a series of its own: "DC-4 corrects SI-12" can be read in the G/L without
    opening anything, and manual journals keep their own numbers.
17. **[orchestrator] The text of a correction line is `"{DC-n} {source document number}"`** (or `"{DC-n} #{sequence}"`
    when the source has no number). It never copies the source line's text, which could hold a person's name (ADR
    0024, invoice-line-person-names). The entry's description is the command's `description`, else "Dimension
    correction".
18. **[orchestrator] The compensating command is `journal.reverse-dimension-correction`.** It posts the negation of
    the correction's entries (dimensions verbatim, `JournalEntry.Reverse`) under the same number, with kind
    `ledger.dimension-correction-reversal`. The date is each entry's own unless one is given. The lines' current
    dimensions go back to what they were. Only the latest correction of each of its lines can be reversed
    (`journal.correction-superseded` names the later one), and only once.
19. **[orchestrator] Handlers read a posted entry by sequence:** `IReadContext.PostedEntry(sequence)`, scoped to the
    command's company. Another company's entry, or one not committed yet, reads as null. Posted entries are immutable,
    so the read needs no conflict check. Entries posted by earlier steps of the same plan have no sequence yet and
    cannot be corrected in that plan (*Known limits*). A new ADR records the read.

### Reads, reports and the projection

20. **[orchestrator] Dimension reads.** `dimension.list` (code, name, global slot), the record `dimension` (with its
    values and where it is a default), `dimension.value-list`, and the lookups `dimension` and `dimension-value` (the
    latter filtered by `dimension`). Add `dimension.default-list` (filters `dimension`, `account`, `customer`, `vendor`,
    `item`) and `journal.dimension-line-list` (a document's or one entry's lines with their current dimensions and
    whether they can be corrected). All are paged (paged-read-models) and generated to REST and MCP (#578).
    `DimensionValueRef.Dimension` references the `dimension` lookup. `DimensionValueRef.Value` references
    `dimension-value` with the lookup filter `{ dimension: "$dimension" }`. `SetGlobalDimensions.Global1..4` reference
    `dimension`.
21. **[orchestrator] Subjects' records show and change their defaults.** The account (Finance), customer (Sales),
    vendor (Purchasing) and item (Inventory) records gain the fields `defaultDimensions` (dimension, value, value
    posting) and `defaultDimensionsVersion`, read from finance (each module already depends on finance). They gain the
    action *Default dimensions* (`dimension.set-defaults`, prefilled `subjectKind` = `=customer` …,
    `subjectId` = `$self`, `defaults` = `defaultDimensions`, `expectedVersion` = `defaultDimensionsVersion`).
22. **[orchestrator] Reports and the G/L filter through dimension sets, for any dimension (amends reporting decision 9
    and the projection's key).** The balance projection gains `dimension_set_id` in its key: the design doc's grain.
    Its slot columns stay as posted. `JournalLineQuery` and `PeriodBalanceQuery` gain a set-id filter, and `PeriodBalance`
    rows carry the set id. Finance keeps an index per dimension: set id → value, folded from `dimension.set-registered`.
    A filter `CODE:VALUE` becomes "the sets that hold this value" for any dimension, global or not. So:
    - a dimension made global later filters and shows on the lines posted before (the backfill #404 asks for). The
      projection is rebuilt once, when the key changes, and no `dimension.set-global` needs a rebuild afterwards:
      remapping the slots changes no report number (INV8);
    - "global" now decides which dimensions the G/L shows as columns by default and which slot columns new lines store;
    - the year-end close carries the set id on its closing lines (amends year-end decision 3), so a set filter finds
      them. One closing line is posted per account, slots *and* set id, with the slots still copied verbatim (YE15a
      holds);
    - G/L detail lines and an account's journal lines carry the line's dimension values (from its set). The web shows
      one column per global dimension with the value from the set (DW11);
    - `GET /reports/run/{code}` and `run_report` gain `columnsBy` (a dimension code). Each non-formula column becomes
      one column per value of that dimension with a non-zero cell (in code order), then "No {CODE}" when non-zero, then
      the column itself as the total. Formula columns stay once, computed on the totals. This is the "P&L per business
      line" of #404, for any report definition.

### The rule

23. **[orchestrator] Which values a line gets is a replaceable rule, `finance.line-dimensions`** (#549, ADR 0041). The
    built-in is decisions 5 and 6. A company can bind a provider. The line's own values are the external path, and a
    provider can add to them but never drop them. The value postings (decision 9) and the slot columns are not part of
    the rule. Details are in *Replaceable rules*.

### Web

24. **[orchestrator] One dimension set editor for every list of `DimensionValueRef`**, top-level or inside a line. The
    UI metadata generator marks every such member `widget: "dimension-set"` (a new widget type). The grid cell shows
    `DEPT=SALES, LINE=SIDE`, sorted by code, and opens an editor with one row per dimension: a dimension picker, then a
    value picker filtered by that row's dimension. `adapt.ts` stops keeping such lists as hidden `nested` data. Inside
    a list row, a `$name` in a lookup filter names the row's own member first (a change to `resolveLookupFilter`).
25. **[orchestrator] Dimensions page.** *Setup → Dimensions*: the list, the record (values, "Default for"), *New
    dimension*, *New value*. A *Global dimensions* panel shows the four slots and sends only the slots changed:
    `{ global2: "LINE" }`, or `{ global1: null }` for a cleared one. It asks the reason and simulates first.
26. **[orchestrator] The correction screen** (`/corrections/dimensions`) opens from *Correct dimensions* on every
    record that shows journal entries (`Journal: true`: posted invoices and credit memos, bank postings, general
    journals). It also opens from a row of an account's journal lines. It lists the lines from
    `journal.dimension-line-list`; lines that cannot be corrected are shown greyed with the reason. Each correctable
    line has a *New dimensions* editor. *Set for all lines* puts one dimension value into every correctable line's new
    set. A line that matches several reasons is shown with the first, in the order of `NotCorrectable` (Model). The screen has posting date (empty: the lines' own dates) and reason fields, *Simulate* and *Post*. Only
    changed lines are sent.
27. **[orchestrator] Reports page.** A dimension filter picker (any dimension, then its value; repeatable) writes
    `dimension=CODE:VALUE` to the address. A *Columns by* picker writes `columnsBy=CODE`. G/L detail shows one column
    per global dimension.

## Model

```csharp
// NewDay.Modules.Finance — DimensionSetup.cs (changed, #411)
[ContractName("dimension.set-global")] [RequiresReason]
public sealed record SetGlobalDimensions(
    Guid CommandId,
    [Label("en", "Global dimension 1"), Label("et", "Globaalne dimensioon 1"), Reference(FinanceReadNames.Dimension)] Optional<string?>? Global1 = null,
    [/* … 2 */] Optional<string?>? Global2 = null,
    [/* … 3 */] Optional<string?>? Global3 = null,
    [/* … 4 */] Optional<string?>? Global4 = null) : Command(CommandId);
// dimension.global-set (GlobalDimensionsSet) is unchanged.

public sealed record DimensionValueRef(
    [Label("en", "Dimension"), Label("et", "Dimensioon"), Reference(FinanceReadNames.Dimension)] string Dimension,
    [Label("en", "Value"), Label("et", "Väärtus"), Reference(FinanceReadNames.DimensionValue), LookupFilter("dimension", "$dimension")] string Value);
// Unchanged shape; the references and the lookup filter are new. LookupFilter is a new attribute that the UI metadata
// generator writes as `lookupFilter` (today only view field hints carry one). Every list of it gets widget "dimension-set".

// NewDay.Modules.Finance — DimensionDefaults.cs (new)
public enum DimensionSubjectKind { Account, Customer, Vendor, Item }                // account | customer | vendor | item
public enum DimensionValuePosting { None, CodeMandatory, SameCode, NoCode }         // none | code-mandatory | same-code | no-code

public sealed record DefaultDimension(
    [Label("en", "Dimension"), Label("et", "Dimensioon"), Reference(FinanceReadNames.Dimension)] string Dimension,
    [Label("en", "Value"), Label("et", "Väärtus"), Reference(FinanceReadNames.DimensionValue), LookupFilter("dimension", "$dimension")] string? Value = null,
    [Label("en", "Value posting"), Label("et", "Väärtuse reegel")] DimensionValuePosting ValuePosting = DimensionValuePosting.None);

[ContractName("dimension.set-defaults")]
[Label("en", "Set default dimensions"), Label("et", "Määra vaikedimensioonid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SetDefaultDimensions(
    Guid CommandId,
    [Label("en", "Subject kind"), Label("et", "Objekti liik")] DimensionSubjectKind SubjectKind,
    [Label("en", "Subject"), Label("et", "Objekt")] string SubjectId,
    [Label("en", "Default dimensions"), Label("et", "Vaikedimensioonid")] IReadOnlyList<DefaultDimension> Defaults,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

[ContractName("dimension.defaults-set")]
public sealed record DefaultDimensionsSet(DimensionSubjectKind SubjectKind, string SubjectId, IReadOnlyList<DefaultDimension> Defaults) : Event;

// stream finance.dimension-defaults/{company}:{kind}:{id}; Defaults sorted by dimension code
public sealed record DimensionDefaultsState(DimensionSubjectKind SubjectKind, string SubjectId, IReadOnlyList<DefaultDimension> Defaults, long Version);

// The rule (decision 23)
public static class FinanceSlots
{
    public static readonly ProviderSlot<LineDimensionsRequest, LineDimensionsResult> LineDimensions =
        ProviderSlot.Chained<LineDimensionsRequest, LineDimensionsResult>("finance.line-dimensions", LineDimensionRules.BuiltIn, LineDimensionRules.Check);
}

/// <param name="Command">The posting command's contract name, e.g. sales.post-invoice.</param>
/// <param name="Line">The line's own values (empty for none).</param>
/// <param name="Sources">Every subject of the line in priority order (party, item, account), each with its defaults (possibly none).</param>
[ContractName("finance.line-dimensions-request")]
public sealed record LineDimensionsRequest(CompanyId Company, string Command, IReadOnlyList<DimensionValueRef> Line, IReadOnlyList<SubjectDefaults> Sources) : IRuleRequest;
public sealed record SubjectDefaults(DimensionSubjectKind Kind, string Id, IReadOnlyList<DefaultDimension> Defaults);

[ContractName("finance.line-dimensions-result")]
public sealed record LineDimensionsResult(IReadOnlyList<DimensionValueRef> Values);

public sealed record DimensionSubject(DimensionSubjectKind Kind, string Id);
public sealed record LineDimensionInput(string Command, IReadOnlyList<DimensionValueRef>? Line, DimensionSubject? Party, string? Item, string? Account);
public static class LineDimensions
{
    /// The line's dimensions: rule, then DimensionSets.Resolve, then the value postings; errors on `field`.
    public static DimensionResolution Resolve(CompanyId company, LineDimensionInput input, string field, IReadContext reads);
}

// Reads (FinanceReadNames): Dimension = "dimension" (record and lookup), DimensionValue = "dimension-value" (lookup),
// DimensionList = "dimension.list", DimensionValueList = "dimension.value-list", DimensionDefaultList = "dimension.default-list"
public sealed record DimensionRow(string Code, string Name, int? GlobalSlot);
public sealed record DimensionValueRow(string Dimension, string Code, string Name);
public sealed record DimensionDefaultRow(string Id /* {kind}:{id}:{dimension} */, DimensionSubjectKind SubjectKind, string SubjectId,
    string Dimension, string? Value, DimensionValuePosting ValuePosting);
// Index: finance.dimension-set-index/{company}:{dimension} → DimensionSetIndexState(IReadOnlyDictionary<long, string> ValueBySet)

// NewDay.Modules.Ledger — DimensionCorrections.cs (new)
public sealed record DimensionCorrectionLine(
    [Label("en", "Entry"), Label("et", "Kanne")] long Sequence,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "New dimensions"), Label("et", "Uued dimensioonid")] IReadOnlyList<DimensionValueRef> Dimensions);

[ContractName("journal.correct-dimensions")]
[RequiresReason]
[Label("en", "Correct dimensions"), Label("et", "Paranda dimensioone")]
[Keywords("en", "dimension correction", "reclass"), Keywords("et", "dimensioonide parandus", "ümberliigitus")]
public sealed record CorrectLineDimensions(
    Guid CommandId,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<DimensionCorrectionLine> Lines,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate = null,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null) : Command(CommandId);

[ContractName("journal.reverse-dimension-correction")]
[RequiresReason]
[Label("en", "Reverse dimension correction"), Label("et", "Storneeri dimensioonide parandus")]
public sealed record ReverseDimensionCorrection(
    Guid CommandId,
    [Label("en", "Correction no."), Label("et", "Paranduse nr")] string CorrectionNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate = null) : Command(CommandId);

public sealed record CorrectedLine(long Sequence, int Line, string Account, decimal Amount, DateOnly SourcePostingDate,
    DateOnly PostingDate, string? DocumentNo, IReadOnlyList<DimensionValueRef> From, Dimensions FromDimensions,
    IReadOnlyList<DimensionValueRef> To, Dimensions ToDimensions);

[ContractName("ledger.dimensions-corrected")]        // stream ledger.dimension-correction/{company}:{no}
public sealed record DimensionsCorrected(string No, string Description, IReadOnlyList<CorrectedLine> Lines) : Event;

[ContractName("ledger.line-dimensions-changed")]     // stream ledger.line-dimensions/{company}:{sequence}:{line}
public sealed record LineDimensionsChanged(long Sequence, int Line, string CorrectionNo, Dimensions From, Dimensions To, bool Reversal = false) : Event;

[ContractName("ledger.dimension-correction-reversed")]
public sealed record DimensionCorrectionReversed(string No, DateOnly? PostingDate) : Event;

public sealed record DimensionCorrectionState(DimensionsCorrected Correction, bool Reversed);
public sealed record LineDimensionsState(long Sequence, int Line, IReadOnlyList<LineDimensionsChanged> Changes); // a reversal pops; current = last To

// LedgerNumberSeries (Journals.cs) gains: public const string DimensionCorrection = "DC";

// Read journal.dimension-line-list (LedgerReadNames.DimensionLines); filters documentNo, or sequence + line
public sealed record DimensionLineRow(string Id /* {sequence}:{line} */, long Sequence, int Line, DateOnly PostingDate,
    string? DocumentNo, string Account, string? AccountName, decimal Amount, IReadOnlyList<DimensionValueRef> Dimensions,
    string? CorrectedBy, bool Correctable,
    string? NotCorrectable /* the first that applies: closing | correction | party | stock | cost-object | control-account | no-direct-posting */);

// NewDay.Kernel.Abstractions (changed)
public interface IReadContext { /* … */ PostedEntry? PostedEntry(long sequence); }
public sealed record PostedEntry(long Sequence, DateOnly PostingDate, string? DocumentNo, string? Description, string? Kind,
    bool Closing, IReadOnlyList<JournalLine> Lines);
// JournalLineQuery(…, IReadOnlyList<long>? DimensionSets = null); PeriodBalanceQuery(…, IReadOnlyList<long>? DimensionSets = null)
// PeriodBalance(…, long DimensionSetId); LedgerBalances nets per account, slots and set id.

// NewDay.Modules.Reporting (changed)
// RunReportQuery(…, string? ColumnsBy); GlDetailLine(…, IReadOnlyList<DimensionValueRef> Dimensions)
// NewDay.Modules.Finance AccountJournalLineRow(…, long Sequence, int Line, IReadOnlyList<DimensionValueRef> Dimensions)
```

Records gain (decision 21): `defaultDimensions: DefaultDimension[]`, `defaultDimensionsVersion: long` on the account,
customer, vendor and item record views, and the action *Default dimensions* / *Vaikedimensioonid*.

## Errors

New codes unless marked "existing". Every error has the stable code, the field, the rule and a suggested next command.

| Code | Field | Rule | Suggests |
|---|---|---|---|
| `dimension.not-found` (existing) | `global{n}`, `defaults[i].dimension`, `lines[i].dimensions[j]` | as today | `dimension.create` |
| `dimension.value-not-found` (existing) | `defaults[i].value`, `lines[i].dimensions[j]` | `dimension-value-exists` | `dimension.create-value` |
| `dimension.set-duplicate-dimension` (existing) | `lines[i].dimensions[j]` | `dimension-once-per-set` | the same command, one value per dimension |
| `dimension.global-duplicate` (existing) | `global{n}` | `global-dimension-once` | `dimension.set-global` naming the other slot too |
| `account.not-found`, `customer.not-found`, `vendor.not-found`, `item.not-found` (existing) | `subjectId` | `subject-exists` | `account.create`, `customer.create`, `vendor.create`, `item.create` |
| `dimension.default-duplicate` | `defaults[i].dimension` | `dimension-once-per-subject` | `dimension.set-defaults` with the dimension once |
| `dimension.default-value-required` | `defaults[i].value` | `same-code-needs-value` | `dimension.set-defaults` with a value |
| `dimension.default-value-not-allowed` | `defaults[i].value` | `no-code-without-value` | `dimension.set-defaults` without the value |
| `dimension.defaults-version-conflict` | `expectedVersion` | `version-current` | read `dimension.default-list` again |
| `dimension.value-posting-mandatory` | `lines[i].dimensions` | `code-mandatory` | the same command with a value of the dimension |
| `dimension.value-posting-same-code` | `lines[i].dimensions` | `same-code` | the same command with the required value |
| `dimension.value-posting-no-code` | `lines[i].dimensions` | `no-code` | the same command without the dimension |
| `kernel.rule-result-invalid` (existing) | — | the slot's check | `rule-binding.set` (unbind or fix the provider) |
| `journal.line-not-found` | `lines[i].sequence` or `lines[i].line` | `line-exists` | read `journal.dimension-line-list` |
| `journal.line-not-correctable` | `lines[i]` | `correctable-line` (args: the reason) | none (*Known limits*) |
| `journal.correction-duplicate-line` | `lines[i]` | `line-once` | the same command with the line once |
| `journal.correction-of-correction` | `lines[i]` | `correct-the-source` | `journal.correct-dimensions` on the source line |
| `journal.correction-unchanged` | `lines[i].dimensions` | `dimensions-change` | none |
| `journal.person-only` (existing) | — | `journal-by-a-person` | none (a person posts) |
| `period.closed` (existing) | `postingDate` | as today | the same command with `postingDate` in an open period |
| `kernel.unknown-number-series` (existing) | — | as today | `countrypack.acknowledge-update` |
| `journal.correction-not-found` | `correctionNo` | `correction-exists` | none |
| `journal.correction-already-reversed` | `correctionNo` | `reverse-once` | none |
| `journal.correction-superseded` | `correctionNo` | `reverse-latest-first` (args: the later number) | `journal.reverse-dimension-correction` with the later number |
| `journal.reverse-before-posting` (existing) | `postingDate` | as today | the same command with a later date |
| `report.dimension-not-found`, `report.dimension-value-not-found` (existing) | as today; `columnsBy` | as today | `dimension.list` |

Messages name the subject by kind and id and the dimension, never a party's name: "Customer cA posts dimension LINE
only as SIDE." `report.dimension-not-global` is no longer raised (decision 22); the code stays in the catalog.

## Scenarios

### 1. Global slots take a partial payload (#411)

- **GS1 — Left out keeps.** When `dimension.set-global { global2: "LINE" }` (reason "Business line analysis"). Then
  `dimension.global-set { global1: "DEPT", global2: "LINE", global3: null, global4: null }`.
- **GS2 — Null clears.** Given GS1. When `{ global1: null }`. Then `dimension.global-set { global1: null, global2:
  "LINE", global3: null, global4: null }`.
- **GS3 — A move needs both slots.** Given GS1. When `{ global1: "LINE" }`. Then refused `dimension.global-duplicate`
  (`global1`): LINE would fill slots 1 and 2.
- **GS4 — Swap.** Given GS1. When `{ global1: "LINE", global2: "DEPT" }`. Then `dimension.global-set { global1: "LINE",
  global2: "DEPT", global3: null, global4: null }`.
- **GS5 — Nothing changes.** When `{}` or `{ global1: "DEPT" }`. Then accepted and nothing is saved (no event).
- **GS6 — Unknown dimension.** When `{ global3: "REGION" }`. Then refused `dimension.not-found` (`global3`).
- **GS7 — The contract agrees everywhere (the issue's contract test).** In `contracts/openapi.json` the request schema of
  `dimension.set-global` lists `commandId` as required, and not `global1`–`global4` (today it lists all five). Each of
  the four is typed `["string","null"]` with `x-null-clears: true` and references the `dimension` lookup. The MCP tool's
  input schema in `contracts/mcp-tools.json` is the same. In `contracts/ui-metadata.json` the four fields are
  `required: false, nullable: true, nullClears: true`. `CommandReader` reads `{ commandId, global2: "LINE" }` with
  `Global1`, `Global3`, `Global4` left out, where it used to refuse `contract.invalid-payload` "global1 is required".
- **GS8 — Posted lines keep their slot columns.** Given Invoice A1 posted with `[DEPT=SALES, LINE=SIDE]` while LINE is
  not global (e1 line 1: `global_dim_1` = SALES, `global_dim_2` null). When GS1. Then no `journal_line` row changes.
  A line posted on 1 Dec with `[LINE=SIDE]` stores `global_dim_2` = SIDE. DP1 shows what the reports see.

### 2. Reads

- **DR1 — List.** `dimension.list` returns `DEPT` "Department" global slot 1 and `LINE` "Business line" global slot
  null, sorted by code. `q=bus` returns LINE only.
- **DR2 — Record.** Record `dimension` `LINE`: code, name and global slot; the related list *Values* / *Väärtused*
  (`dimension.value-list`, `dimension=LINE`) shows MAIN "Main business" and SIDE "Side business"; the related list
  *Default for* / *Vaikedimensioonina* (`dimension.default-list`, `dimension=LINE`); the action *New value* / *Uus
  väärtus* (`dimension.create-value`, `dimensionCode` = `$self`).
- **DR3 — Lookups.** Lookup `dimension` gives `{ id: "DEPT", label: "DEPT Department" }` and `{ id: "LINE", label:
  "LINE Business line" }`. Lookup `dimension-value` with `dimension=LINE` gives MAIN and SIDE; without `dimension` it
  gives no options.
- **DR4 — UI metadata.** Every member whose type is a list of `DimensionValueRef` has `widget: "dimension-set"`, at the
  top level (`project.create` `dimensions`) and in lines (`sales.post-invoice` `lines[].dimensions`, `journal.post`,
  `bank-entry.post-to-account`, `purchase.post-invoice`, the order commands, the stock commands). Its `dimension`
  references `dimension`. Its `value` references `dimension-value` with `lookupFilter: { dimension: "$dimension" }`.
- **DR5 — Agents.** The reads are agent-visible (company text) and generated as MCP tools.

### 3. Default dimensions

- **DF1 — Set.** When `dimension.set-defaults { subjectKind: "customer", subjectId: "cA", defaults: [{ dimension:
  "LINE", value: "SIDE" }] }`. Then `dimension.defaults-set { subjectKind: "customer", subjectId: "cA", defaults:
  [{ dimension: "LINE", value: "SIDE", valuePosting: "none" }] }` (version 1). `dimension.default-list?customer=cA`
  has one row.
- **DF2 — Replace.** Given DF1. When `defaults: [{ dimension: "LINE", value: "SIDE", valuePosting: "same-code" },
  { dimension: "DEPT", valuePosting: "code-mandatory" }]`. Then version 2 with the two defaults sorted by dimension
  (DEPT, LINE).
- **DF3 — Clear.** Given DF2. When `defaults: []`. Then version 3 with no defaults, and the list is empty.
- **DF4 — Nothing changes.** Given DF1. When the same list again. Then accepted, nothing saved.
- **DF5 — An account.** When `{ subjectKind: "account", subjectId: "4100", defaults: [{ dimension: "DEPT", value:
  "ADMIN" }] }`. Then `dimension.defaults-set` on `finance.dimension-defaults/{company}:account:4100`.
- **DF6 — Unknown subject.** Customer `c-none` → `customer.not-found` (`subjectId`), by the Sales validator. Vendor →
  `vendor.not-found`; item `NOPE` → `item.not-found`; account 9999 → `account.not-found`.
- **DF7 — Unknown dimension or value.** `[{ dimension: "REGION", value: "N" }]` → `dimension.not-found`
  (`defaults[0].dimension`). `[{ dimension: "LINE", value: "NOPE" }]` → `dimension.value-not-found` (`defaults[0].value`).
- **DF8 — One default per dimension.** `[{ LINE, SIDE }, { LINE, MAIN }]` → `dimension.default-duplicate`
  (`defaults[1].dimension`).
- **DF9 — Value posting needs (or forbids) a value.** `[{ dimension: "LINE", valuePosting: "same-code" }]` →
  `dimension.default-value-required` (`defaults[0].value`). `[{ dimension: "LINE", value: "SIDE", valuePosting:
  "no-code" }]` → `dimension.default-value-not-allowed` (`defaults[0].value`).
- **DF10 — Version.** Given DF2. When `expectedVersion: 1`. Then `dimension.defaults-version-conflict`
  (`expectedVersion`).
- **DF11 — Nine vendors in one plan (the case).** When a plan of nine `dimension.set-defaults` steps, one per vendor
  V1…V9, each `[{ LINE, SIDE }]`. Then nine `dimension.defaults-set` events in one commit. The plan's simulation writes
  nothing.
- **DF12 — On the subject's record.** Given DF1. Customer A's record has `defaultDimensions = [{ dimension: "LINE",
  value: "SIDE", valuePosting: "none" }]`, `defaultDimensionsVersion = 1` and the action *Default dimensions*,
  prefilled as in decision 21. The same holds on the vendor, item and account records.

### 4. Lines get their dimensions

- **DL1 — The customer's default fills the revenue line.** Given DF1. When Invoice A1 with a line without dimensions.
  Then e1 line 1 = 3000 −1,000.00 with values `[LINE=SIDE]` (`global_dim_1` null, set `s(LINE=SIDE)`, registered by
  `dimension.set-registered` on first use). Lines 0 and 2 have no dimensions, as today. The line in
  `sales.invoice-posted` has the same dimensions.
- **DL2 — Merge per dimension.** Given DF1. When Invoice A1 with the line `[DEPT=SALES]`. Then `[DEPT=SALES,
  LINE=SIDE]`, `global_dim_1` = SALES.
- **DL3 — The line's own value wins.** Given DF1. When the line is `[LINE=MAIN]`. Then `[LINE=MAIN]`.
- **DL4 — The party before the account.** Given DF1 and account 3000 with `[DEPT=SALES, LINE=MAIN]`. When Invoice A1
  without line dimensions. Then `[DEPT=SALES, LINE=SIDE]`.
- **DL5 — No defaults, no change.** Customer B, no defaults anywhere: every line posts with its own values only. Every
  existing scenario of the six families stays as it is.
- **DL6 — General journal.** Given account 4100 with `[DEPT=ADMIN]`. When `journal.post` on 1 Dec 2026 "Office
  supplies": 4100 +50.00 and 1020 −50.00, no dimensions. Then GJ-1: 4100 +50.00 `[DEPT=ADMIN]` (`global_dim_1` ADMIN),
  1020 −50.00 with no dimensions.
- **DL7 — Recurring journal.** Given DL6's default and a template whose line 4100 has no dimensions. When
  `journal.post-recurring`. Then the posted 4100 line has `[DEPT=ADMIN]`, and the template still has none.
- **DL8 — Bank posting: vendor and account.** Given vendor V with `[LINE=SIDE]` and account 4100 with `[DEPT=ADMIN]`.
  When a bank entry of −124.00 (2 Dec 2026) is posted with `bank-entry.post-to-account { lines: [{ account: "4100" }],
  vendorId: "vV" }`. Then BP-1: 4100 +124.00 `[DEPT=ADMIN, LINE=SIDE]` and 1020 −124.00 with no dimensions.
- **DL9 — Purchase invoice.** Given vendor V with `[LINE=SIDE]`. When Invoice V1 without line dimensions. Then e2
  line 1 = 4000 +300.00 `[LINE=SIDE]`. Lines 0 (2100) and 2 (1310) have none.
- **DL10 — Standalone credit memo.** Given DF1. When `sales.post-standalone-credit-memo` for customer A, one line of
  200.00 SERVICES STANDARD without dimensions. Then its 3000 line is +200.00 `[LINE=SIDE]`.
- **DL11 — A credit memo of an invoice keeps the invoice's values.** Given DL1, after which customer A's defaults
  become `[LINE=MAIN]`. When `sales.post-credit-memo` for SI-1. Then its 3000 line is +1,000.00 `[LINE=SIDE]`.
- **DL12 — Order lines: party and item.** Given DF1 and item ITEM-1 with `[DEPT=SALES]`. When `sales.create-order` for
  customer A with one line ITEM-1, quantity 2, unit price 50.00, no dimensions. Then the order line's dimensions are
  `[DEPT=SALES, LINE=SIDE]`. Its shipment's SNI line and its invoice line carry them, as with explicit values today.
- **DL13 — The party before the item.** Given DF1 and ITEM-1 with `[LINE=MAIN]`. When DL12's order. Then
  `[LINE=SIDE]`.
- **DL14 — No code keeps a dimension unfilled.** Given DF1 and account 3100 with `[{ LINE, no-code }]`. When a bank
  entry of +100.00 is posted to 3100 with `customerId: "cA"`. Then 3100 −100.00 has no LINE value (and no
  dimensions), 1020 +100.00.
- **DL15 — Same code is filled first.** Given DF1 (customer A: LINE=SIDE, none) and ITEM-1 with `[{ LINE, MAIN,
  same-code }]`. When DL12's order. Then `[LINE=MAIN]`, and the value postings pass.
- **DL16 — A bound provider replaces the built-in.** Given account 4100 with `[DEPT=ADMIN]` and a test provider bound
  to `finance.line-dimensions` that returns the line's values plus `LINE=MAIN` and ignores the defaults. When DL6's
  journal. Then 4100 +50.00 is `[LINE=MAIN]` and 1020 −50.00 is `[LINE=MAIN]`.
- **DL17 — The provider must keep the line's values.** Given a provider that drops them. When DL6's journal with the
  4100 line `[DEPT=SALES]`. Then refused `kernel.rule-result-invalid`.
- **DL18 — The provider's values are checked like any.** Given a provider that returns `LINE=NOPE`. When DL6's journal.
  Then refused `dimension.value-not-found` (`lines[0].dimensions[0]`).
- **DL19 — Simulate shows the filled values.** Simulating DL6 returns GJ-1's lines with `[DEPT=ADMIN]` on the 4100 line
  and writes nothing; simulating DL1 does the same for e1 line 1 with `[LINE=SIDE]`.

### 5. Value postings

- **VP1 — Code mandatory with a default value.** Given account 4100 with `[{ DEPT, ADMIN, code-mandatory }]`. When DL6's
  journal. Then 4100 +50.00 `[DEPT=ADMIN]`.
- **VP2 — Code mandatory without one.** Given account 4100 with `[{ DEPT, code-mandatory }]`. When DL6's journal. Then
  refused `dimension.value-posting-mandatory` (`lines[0].dimensions`), "Account 4100 needs a value of dimension DEPT."
  With the line `[DEPT=SALES]` it posts.
- **VP3 — Same code.** Given customer A with `[{ LINE, SIDE, same-code }]`. When Invoice A1 with the line `[LINE=MAIN]`.
  Then refused `dimension.value-posting-same-code` (`lines[0].dimensions`), "Customer cA posts dimension LINE only as
  SIDE."
- **VP4 — No code.** Given account 3100 with `[{ LINE, no-code }]`. When `journal.post` 3100 −100.00 `[LINE=MAIN]` and
  1020 +100.00. Then refused `dimension.value-posting-no-code` (`lines[0].dimensions`).
- **VP5 — Two rules that cannot both hold.** Given customer A with `[{ LINE, SIDE, same-code }]` and account 3000 with
  `[{ LINE, MAIN, same-code }]`. When Invoice A1. Then refused `dimension.value-posting-same-code`
  (`lines[0].dimensions`), naming account 3000: the party's SIDE was filled first.
- **VP6 — After a bound provider.** Given VP3's default and a provider that returns `[LINE=MAIN]` for a line without
  values. When Invoice A1. Then refused `dimension.value-posting-same-code`.
- **VP7 — Order line.** Given ITEM-1 with `[{ DEPT, code-mandatory }]`. When DL12's order with no DEPT anywhere. Then
  refused `dimension.value-posting-mandatory` (`lines[0].dimensions`).
- **VP8 — Lines without dimensions by design are not checked.** Given account 2410 with `[{ DEPT, code-mandatory }]`.
  When Invoice A1. Then it posts (the tax line carries no dimensions and is not checked).
- **VP9 — Not retroactive.** Given Invoice A1 posted without LINE, after which account 3000 gets `[{ LINE,
  code-mandatory }]`. Then e1 is unchanged and nothing is flagged. The next posting to 3000 needs a LINE value.

### 6. Correcting a posted line's dimensions

Given for §6–§7: Invoice A1 posted with the line `[DEPT=SALES]` (e1 line 1 = 3000 −1,000.00, `global_dim_1` SALES,
set `s(DEPT=SALES)`) and Invoice V1 with `[DEPT=ADMIN]` (e2 line 1 = 4000 +300.00, `s(DEPT=ADMIN)`). No defaults. A
person runs the commands.

- **DC1 — One line, on its own date.** When `journal.correct-dimensions { lines: [{ sequence: e1, line: 1, dimensions:
  [DEPT=SALES, LINE=SIDE] }] }`, reason "Customer A is side business". Then:
  - `dimension.set-registered` for `s(DEPT=SALES, LINE=SIDE)` (first use);
  - entry DC-1 on 10 Nov 2026, kind `ledger.dimension-correction`, description "Dimension correction":
    line 0 = 3000 +1,000.00 with e1 line 1's dimensions verbatim (`global_dim_1` SALES, `s(DEPT=SALES)`), text
    "DC-1 SI-1"; line 1 = 3000 −1,000.00, `global_dim_1` SALES, `s(DEPT=SALES, LINE=SIDE)`, text "DC-1 SI-1";
  - `ledger.dimensions-corrected { no: "DC-1", lines: [{ sequence: e1, line: 1, account: "3000", amount: -1000.00,
    sourcePostingDate: 2026-11-10, postingDate: 2026-11-10, documentNo: "SI-1", from: [DEPT=SALES], to: [DEPT=SALES,
    LINE=SIDE], … }] }`;
  - `ledger.line-dimensions-changed { sequence: e1, line: 1, correctionNo: "DC-1", from: (SALES, –, –, –,
    s(DEPT=SALES)), to: (SALES, –, –, –, s(DEPT=SALES, LINE=SIDE)) }`.

  Account 3000 in November is −1,000.00 before and after. DEPT=SALES in November is −1,000.00 before and after.
  LINE=SIDE in November goes from 0.00 to −1,000.00. No row of e1 changes.
- **DC2 — Several lines on their own dates.** When `lines: [{ e1, 1, [DEPT=SALES, LINE=SIDE] }, { e2, 1, [DEPT=ADMIN,
  LINE=SIDE] }]`. Then DC-1 has two entries. On 10 Nov: 3000 +1,000.00 `s(DEPT=SALES)` and 3000 −1,000.00
  `s(DEPT=SALES, LINE=SIDE)`. On 20 Nov: 4000 −300.00 `s(DEPT=ADMIN)` and 4000 +300.00 `s(DEPT=ADMIN, LINE=SIDE)`.
  There is one `ledger.dimensions-corrected` with both lines and two `ledger.line-dimensions-changed`.
- **DC3 — One posting date.** DC2 with `postingDate: 2026-12-01`. Then DC-1 is one entry on 1 Dec with the four lines.
  November's analysis is unchanged. December per account: 3000 LINE=SIDE −1,000.00, no LINE +1,000.00; 4000 LINE=SIDE
  +300.00, no LINE −300.00. The correction adds 0.00 to every account's December balance.
- **DC4 — A closed period.** Given November closed. When DC1. Then refused `period.closed` (`postingDate`), whose next
  step names 1 Dec 2026. With `postingDate: 2026-12-01` it posts on 1 Dec.
- **DC5 — Corrected again.** Given DC1. When `{ e1, 1, [DEPT=SALES, LINE=MAIN] }`. Then DC-2 on 10 Nov: 3000 +1,000.00
  with DC-1 line 1's dimensions verbatim (`s(DEPT=SALES, LINE=SIDE)`) and 3000 −1,000.00 `s(DEPT=SALES, LINE=MAIN)`.
  LINE=SIDE in November is back to 0.00; LINE=MAIN is −1,000.00.
- **DC6 — After a remap, the first line still cancels what is stored.** Given DC1, then GS1 (LINE becomes global 2).
  When `{ e1, 1, [DEPT=SALES] }`. Then DC-2: line 0 = 3000 +1,000.00 with (`global_dim_1` SALES, `global_dim_2` null,
  `s(DEPT=SALES, LINE=SIDE)`), copied from DC-1 line 1 and not rebuilt; line 1 = 3000 −1,000.00 with (SALES, null,
  `s(DEPT=SALES)`).
- **DC7 — Unchanged.** When `{ e1, 1, [DEPT=SALES] }` on the givens. Then refused `journal.correction-unchanged`
  (`lines[0].dimensions`).
- **DC8 — Lines that cannot be corrected.** `{ e1, 0, … }` (1200: a control account, with a party) and `{ e1, 2, … }`
  (2410: a control account) → `journal.line-not-correctable` (`lines[0]`), reasons `party` and `control-account` (the
  first reason that applies, in the order of `NotCorrectable`). A closing line → `closing`; an inventory line of a
  stock document → `stock`; a line on an account with direct posting off that names no party, stock or cost object →
  `no-direct-posting`.
- **DC9 — Not found.** Sequence 999999 → `journal.line-not-found` (`lines[0].sequence`); `{ e1, 7 }` → the same code
  (`lines[0].line`). An entry of another company reads as not found.
- **DC10 — A line twice.** `[{ e1, 1, … }, { e1, 1, … }]` → `journal.correction-duplicate-line` (`lines[1]`).
- **DC11 — A correction's own line.** Given DC1. `{ sequence: DC-1's entry, line: 1, … }` →
  `journal.correction-of-correction` (`lines[0]`), suggesting the command on e1 line 1.
- **DC12 — Values are checked.** `[DEPT=SALES, LINE=NOPE]` → `dimension.value-not-found` (`lines[0].dimensions[1]`).
  `[LINE=MAIN, LINE=SIDE]` → `dimension.set-duplicate-dimension`.
- **DC13 — The account's value postings.** Given DC1, then account 3000 gets `[{ LINE, code-mandatory }]`. When
  `{ e1, 1, [DEPT=SALES] }`. Then refused `dimension.value-posting-mandatory` (`lines[0].dimensions`).
- **DC14 — Persons only.** An agent runs DC1 → refused `journal.person-only`. Simulating it as an agent shows the same
  refusal.
- **DC15 — No series.** Given a company whose pack has no series DC → `kernel.unknown-number-series`.
- **DC16 — Simulate.** Simulating DC1 returns DC-1's entry and events and writes nothing. No number is drawn, and e1
  line 1's current dimensions stay `[DEPT=SALES]`.
- **DC17 — Two at once.** Two corrections of e1 line 1 (to `[LINE=SIDE]` and to `[LINE=MAIN]`) decided at the same time.
  One commits. The other conflicts on `ledger.line-dimensions/{company}:e1:1` and reruns. Its line 0 copies the first
  one's new dimensions. Each entry sums to zero, and the line's current dimensions are the second one's.
- **DC18 — The lines of a document.** Given DC1. `journal.dimension-line-list?documentNo=SI-1` returns
  `e1:0` (1200, +1,240.00, no dimensions, not correctable: `party`), `e1:1` (3000, −1,000.00, `[DEPT=SALES, LINE=SIDE]`,
  `correctedBy` DC-1, correctable) and `e1:2` (2410, −240.00, not correctable: `control-account`). DC-1's own lines are
  listed under `documentNo=DC-1`, not correctable (`correction`).

### 7. Reversing a correction

- **DX1 — Reverse.** Given DC1. When `journal.reverse-dimension-correction { correctionNo: "DC-1" }` (reason). Then an
  entry DC-1 on 10 Nov, kind `ledger.dimension-correction-reversal`: 3000 −1,000.00 `s(DEPT=SALES)` and 3000
  +1,000.00 `s(DEPT=SALES, LINE=SIDE)`. Events: `ledger.dimension-correction-reversed { no: "DC-1", postingDate: null }`
  and `ledger.line-dimensions-changed { e1, 1, "DC-1", from: s(DEPT=SALES, LINE=SIDE), to: s(DEPT=SALES), reversal:
  true }`. LINE=SIDE in November is 0.00 again. e1 line 1 can be corrected again from `[DEPT=SALES]`.
- **DX2 — On a given date.** DX1 with `postingDate: 2026-12-01` → the negation posts on 1 Dec. A date before the
  correction → `journal.reverse-before-posting` (`postingDate`). November closed and no date given → `period.closed`.
- **DX3 — Latest first.** Given DC1 and DC5 (DC-2). Reversing DC-1 → `journal.correction-superseded` (`correctionNo`),
  naming DC-2. Reversing DC-2 and then DC-1 is accepted, and e1 line 1 is back to `[DEPT=SALES]`.
- **DX4 — Once.** Given DX1. Reversing DC-1 again → `journal.correction-already-reversed`; `DC-99` →
  `journal.correction-not-found`; an agent → `journal.person-only`.

### 8. Any dimension in reports and the G/L

Given for §8: SI-1 = Invoice A1 posted with `[DEPT=SALES, LINE=SIDE]` while LINE is not global. SI-2 = customer B,
15 Nov, 500.00, `[DEPT=SALES]` (3000 −500.00). SI-3 = customer B, 16 Nov, 200.00, `[LINE=MAIN]` (3000 −200.00).

- **DP1 — Made global later, seen on earlier lines.** When `dimension.set-global { global2: "LINE" }` on 1 Dec. Then no
  journal row changes (SI-1's line keeps `global_dim_2` null). `GET /reports/gl-detail?from=2026-11-01&to=2026-11-30&
  accounts=3000&dimension=LINE:SIDE` lists SI-1's line only (−1,000.00, dimensions `[DEPT=SALES, LINE=SIDE]`).
  `GET /reports/run/IS?from=2026-11-01&to=2026-11-30&dimension=LINE:SIDE` shows revenue 1,000.00. Both answers are the
  same before the remap.
- **DP2 — A non-global dimension filters.** Before DP1 (LINE not global): `dimension=LINE:SIDE` is accepted with
  DP1's numbers. `report.define` accepts a row or column filter `LINE:SIDE` (R13 and R28 amended).
- **DP3 — Two filters.** `dimension=DEPT:SALES&dimension=LINE:SIDE` → SI-1 only.
- **DP4 — Corrections count.** Given SI-1 posted with `[DEPT=SALES]` and corrected by DC1. The IS for November with
  `dimension=LINE:SIDE` shows revenue 1,000.00. G/L detail with that filter lists DC-1 line 1 (−1,000.00) only. Without
  the filter, account 3000 lists e1 line 1, DC-1 lines 0 and 1, and the lines of SI-2 and SI-3. Their sum is
  −1,700.00, as before DC1.
- **DP5 — Columns by dimension.** `GET /reports/run/IS?from=2026-11-01&to=2026-11-30&columnsBy=LINE`. Every amount column C
  becomes "C · MAIN", "C · SIDE", "C · No LINE" and "C". The revenue row reads 200.00, 1,000.00, 500.00 and 1,700.00.
  A value with only zero cells has no column, and "No LINE" appears only when it has a non-zero cell. Formula columns
  stay once, computed on the totals. `run_report` takes `columnsBy` the same way.
- **DP6 — Unknown dimension.** `columnsBy=REGION` → `report.dimension-not-found` (`columnsBy`).
- **DP7 — Lines carry their values.** G/L detail lines have `dimensions` (the set's values sorted by code).
  `account.journal-line-list` rows have `sequence`, `line` and `dimensions`.
- **DP8 — The projection by set.** After the key change, `account_period_balance` has one row per account, month,
  slots, set id and closing mark. Rebuilding it from `journal_line` gives the same rows as the incremental projection.
- **DP9 — Year-end close carries the set id.** Given SI-1, SI-2 and SI-3, and then `year-end.close` for 2026. Then the
  closing entry has one line per (account, slots, set id) with a non-zero net. For 3000: +1,000.00 with (SALES,
  `s(DEPT=SALES, LINE=SIDE)`), +500.00 with (SALES, `s(DEPT=SALES)`), +200.00 with (null, `s(LINE=MAIN)`). The slots are
  copied verbatim as in YE15a. IS columns that include closing entries are 0.00 for every LINE value.

### 9. Web

- **DW1 — The dimension set editor in a line grid.** On the sales invoice form the lines grid has a column *Dimensions*
  / *Dimensioonid*. A cell shows `DEPT=SALES, LINE=SIDE` (sorted by code) or nothing. Activating it opens the editor:
  one row per dimension, with a dimension picker (lookup `dimension`) and a value picker (lookup `dimension-value`
  filtered by the row's dimension), *Add dimension* / *Lisa dimensioon*, and a remove button per row. A dimension
  already in the set is not offered again. The form sends `lines[0].dimensions: [{ dimension: "DEPT", value: "SALES" },
  { dimension: "LINE", value: "SIDE" }]`; an empty set is left out.
- **DW2 — Value before dimension.** In a new row the value picker is disabled with the hint *Pick the dimension
  first* / *Vali esmalt dimensioon*.
- **DW3 — Everywhere.** The same editor is in the lines of the purchase invoice, both standalone credit memos, the
  general journal (the `journal-lines` widget), the recurring journal, the bank posting form and the sales and purchase
  order forms. A top-level list (a project's dimensions) uses it instead of the plain grid.
- **DW4 — Simulate shows the filled values.** The simulated entry shows each line's dimensions as text, so the values
  the server filled are seen before *Post*. An error on `lines[i].dimensions` (VP2) is shown on that cell.
- **DW5 — Dimensions page.** *Setup → Dimensions* / *Seadistus → Dimensioonid* lists `dimension.list` (Code, Name,
  Global / Globaalne) with *New dimension*. The record has DR2's lists and action.
- **DW6 — Global dimensions panel.** It shows four slot pickers filled from the rows' global slots. Setting slot 2 to
  LINE and saving asks the reason, simulates, and sends `dimension.set-global { global2: "LINE" }` only. Clearing slot 1
  sends `{ global1: null }`. A refusal (GS3) is shown on the slot.
- **DW7 — Default dimensions on records.** Customer A's record shows *Default dimensions* / *Vaikedimensioonid* as a
  grid (Dimension, Value, Value posting / Väärtuse reegel). The action opens the `dimension.set-defaults` form
  prefilled. Removing a row and saving sends the remaining list with `expectedVersion`. The same holds on the vendor,
  item and account records. Value posting options: *None / Puudub*, *Code mandatory / Kood kohustuslik*, *Same code /
  Sama kood*, *No code / Koodita*.
- **DW8 — Correct dimensions from a document.** SI-1's record offers *Correct dimensions* / *Paranda dimensioone*. The
  screen lists DC18's rows. The rows of 1200 and 2410 are greyed with *Party line* / *Osapoole rida* and *Control
  account* / *Kontrollkonto*. *Set for all lines* / *Määra kõigile ridadele* with LINE = SIDE puts LINE=SIDE into
  the 3000 row's new set, replacing any LINE value. Posting date (empty: *Original dates* / *Algsed kuupäevad*) and
  reason, then *Simulate* shows DC-1's entry and *Post* posts it. Rows whose new set equals the current one are not
  sent; with no changed row, *Post* is disabled.
- **DW9 — From an account's lines.** Account 3000's journal lines (related list) show a *Dimensions* column. A row's menu
  has *Correct dimensions*, which opens the screen with that one line (`journal.dimension-line-list?sequence=e1&line=1`).
- **DW10 — Agents.** For an agent the correction screen shows that a person posts; the agent can simulate.
- **DW11 — Reports.** The reports page has *Dimension filter* / *Dimensiooni filter* (dimension, then value;
  repeatable), which writes `dimension=CODE:VALUE` to the address. *Columns by* / *Veerud dimensiooni järgi* writes
  `columnsBy=CODE`. The "No LINE" column header reads *No LINE* / *LINE puudub*. G/L detail shows a column per global
  dimension (header = code), with the value from the line's `dimensions`.

## Invariants (property-tested)

- **INV1 — Dimension totals equal ledger totals.** For every account, period and dimension D: the sum over the values of
  D of the lines with that value, plus the lines without D, equals the account's total. This holds over
  `journal_line` and over the projection (summed over set ids), for random postings, corrections, reversals of
  corrections and global remaps.
- **INV2 — A correction moves no balance.** After any sequence of postings, corrections and reversals of corrections,
  every account's balance per period, every party's balance and every ledger's sum equal those of the same postings
  without the corrections. Every correction entry sums to zero per account and per ledger.
- **INV3 — A correction moves exactly the analysis.** Correcting line L (account X, amount A, current set s₀) to set s₁
  changes the per-set totals of X in the correction's period by −A at s₀ and +A at s₁, and nothing else. Reversing it
  restores every per-set total.
- **INV4 — The ledger is immutable.** No correction or reversal updates or deletes a `journal_line` or `journal_entry`
  row. A correction of n lines adds exactly 2n lines.
- **INV5 — Current dimensions.** A line's current dimensions are the `To` of its last correction that is not reversed,
  else its posted dimensions. The first line of every correction pair equals them verbatim (slots and set id).
- **INV6 — The built-in rule.** For any request the built-in keeps every value of the line, has each dimension at most
  once, never fills a dimension a *no code* default blocks, fills *same code* values before others, and is
  deterministic. The value-posting checks pass exactly when the result satisfies every default of every source.
- **INV7 — Replay.** Replaying events rebuilds identical defaults, line-dimension states, correction states and the set
  index. Rebuilding the balance projection equals the incremental one.
- **INV8 — Remapping changes no number.** Every report amount filtered or split by any dimension is the same before and
  after any `dimension.set-global`.
- **INV9 — Gapless.** DC numbers are gapless and unique under concurrency and retries (the kernel's numbering).

## Simulate

Every new command is simulated through the commit path: `dimension.set-global` and `dimension.set-defaults` return
their events; the six families return their entries with the resolved dimensions (defaults and the rule included); a
correction and its reversal return their entries, events and number. Simulate writes nothing and draws no number.
Reads (lists, reports) have nothing to simulate.

## Replaceable rules (#549)

- **Slot `finance.line-dimensions`**, a decision rule (`DecisionRule`, title *Line dimensions* / *Rea dimensioonid*,
  description "Which dimension values a posting line gets from its own values and the default dimensions of its party,
  item and account"). It is bound per company with `rule-binding.set`, which is person-only (setup.admin).
- **Request** `finance.line-dimensions-request`: the company, the command's contract name, the line's own values and
  every subject of the line in priority order with its defaults. It carries no names and no amounts.
- **Built-in** (decisions 5 and 6): keep the line's values. Block the dimensions any *no code* default names. Then fill
  *same code* defaults, then the other defaults that have a value, each in source order, skipping dimensions already
  present or blocked. Sort by dimension code.
- **Check**: the result keeps every value of the line, names each dimension at most once, and has non-empty codes.
  Otherwise `kernel.rule-result-invalid`.
- **External path**: explicit values on the line. They always win, and a provider cannot drop them. A correction takes
  explicit values only.
- **Not replaceable**: the value postings (decision 9; validators after any provider) and the slot columns (the
  kernel's, from today's global setup).
- **No marker on events**, as numbering decision 20: the audit record holds the binding version in its read set.
  Adding a marker to some twenty event types would add little.

## Amends

- `docs/specs/slice-4/reporting.md` decision 9 ("Dimension filters are global dimensions only"): any dimension, through
  sets. R13 and R28: a non-global dimension (`PROJ=P1`) is accepted, and `report.dimension-not-global` is no longer
  raised. The tests `StatementTests.cs` 305 and `DefinitionTests.cs` 325–327 change with them.
- `docs/specs/year-end-close.md` decision 3: closing lines keep the slot values verbatim **and** the set id, one per
  (account, slots, set id). YE scenarios that expect set id 0 on closing lines change with it.
- `docs/specs/balance-projection.md` open question 3 and ADR 0029: the key includes `dimension_set_id`, which is the
  design doc's grain. The slot columns stay.
- `docs/specs/slice-4/reports-and-navigation-ui.md` RN19 ("Not in this change": the dimension picker): now in this spec
  (DW11).
- `docs/specs/general-journal-ui.md` and `docs/specs/bank-web.md`: their line grids gain the dimension set editor (DW3).
- The design doc is unchanged: its decisions (four global columns plus a set, mandatory dimensions as validators, the
  projection's grain, closed periods corrected in the first open one) are what this spec builds.

## Not in this change

- Defaults on stock documents, shipments and receipts (beyond what their order lines carry), projects, contracts,
  manufacturing, CRM quotes and payments.
- Header dimensions on documents. Dimensions on receivables, payables, tax, bank and inventory lines.
- Default priorities set per company or per command (replace the rule instead). Dimension combinations (blocked
  pairs). Renaming or blocking dimensions and values.
- Correcting a line with a party, stock or cost object, on a control account, or of a closing entry. "Correct every line
  matching a filter" as one action: an agent or the web builds the list.
- Showing the defaults in the line editor before *Simulate*. A "no value" report filter (only the "No X" column of
  `columnsBy`). Customer and vendor statements, aging and budgets per dimension.

## Known limits

1. A line cannot drop a default without giving another value (decision 5). Workaround: post it, then correct it.
2. A correction checks the account's value postings only. The party and item of the source line are not on it.
3. Value postings on an account whose lines carry no dimensions by design have no effect (VP8). The hint of the value
   posting field says where they are checked: lines of document revenue and expense, journal lines, bank contra lines
   and order lines.
4. Nothing posted before this change is filled in the ledger. Closing entries posted before I13 keep set id 0, so a
   per-set analysis of such a closed year that includes closing entries is off; reopen the year and close it again
   (`year-end.reopen`, `year-end.close`).
5. Correcting a line whose entry was reversed does not correct the reversal. Correct both lines in one command; the
   document screen lists both when they share the number.
6. A correction cannot target an entry posted by an earlier step of the same plan: the entry has no sequence until it
   commits.

## Increments

Each takes one to three hours. Each ends with its scenarios green, fast CI, the `code-reviewer` round, and the system
documentation of the components it touches (`docs/system/components/…`; `reference/` regenerated).

| # | Increment | Scenarios | Hours | After |
|---|---|---|---|---|
| I1 | #411: `dimension.set-global` with optional slots; the contract test across OpenAPI, MCP, UI metadata and the reader | GS1–GS8 | 1–2 | — |
| I2 | Dimension reads: `dimension.list`, record `dimension`, `dimension.value-list`, lookups `dimension` and `dimension-value`; references and lookup filter on `DimensionValueRef` and the global slots; `widget: "dimension-set"` in UI metadata | DR1–DR5 | 2–3 | — |
| I3 | `dimension.set-defaults` (event, state, checks, account subjects), `dimension.default-list` with its index | DF1–DF5, DF6 (account), DF7–DF11 | 2–3 | — |
| I4 | Subject validators (Sales, Purchasing, Inventory); `defaultDimensions` and the action on the account, customer, vendor and item records | DF6 (customer, vendor, item), DF12 | 2 | I3 |
| I5 | Slot `finance.line-dimensions` (built-in, check, `DecisionRule`) and `LineDimensions.Resolve`; used by `journal.post`, `journal.post-recurring`, `bank-entry.post-to-account` | DL5–DL8, DL14, DL16–DL18, DL19 (DL6) | 3 | I3 |
| I6 | Sales and purchase invoices and standalone credit memos use `LineDimensions` | DL1–DL4, DL9–DL11, DL19 (DL1) | 2 | I5 |
| I7 | Sales and purchase order lines use `LineDimensions` (party and item) | DL12, DL13, DL15 | 2 | I5 |
| I8 | Value-posting checks in `LineDimensions.Resolve` | VP1–VP9 | 2–3 | I5, I6 (VP3, VP5, VP6, VP8, VP9), I7 (VP7) |
| I9 | Kernel: `IReadContext.PostedEntry(sequence)` in both kernels, company-scoped; ADR | (DC9 at kernel level) | 1–2 | — |
| I10 | `journal.correct-dimensions`: rules, events, line state, series `DC` (ledger constant and the Estonian pack's next version), `journal.dimension-line-list` | DC1–DC18 | 3 | I9 |
| I11 | `journal.reverse-dimension-correction`; explain facts on correction lines ("corrects SI-1 line 1") | DX1–DX4 | 1–2 | I10 |
| I12 | Kernel: projection key with `dimension_set_id` (schema version + rebuild), set-id filter on `JournalLineQuery` and `PeriodBalanceQuery`, `PeriodBalance.DimensionSetId`, `LedgerBalances` per set; both kernels | DP8 | 3 | — |
| I13 | Year-end close carries the set id (amends year-end decision 3) | DP9 | 1–2 | I12 |
| I14 | Finance set index; report and G/L filters through sets for any dimension (amends reporting decision 9, R13, R28); dimensions on G/L detail lines and account journal lines | DP1–DP4, DP7 | 3 | I12 |
| I15 | `columnsBy` on `GET /reports/run/{code}` and `run_report` | DP5, DP6 | 2–3 | I14 |
| I16 | Web: dimension set editor (`widget: "dimension-set"`, row-scoped lookup filter) in every line grid and for top-level lists; simulate preview | DW1–DW4 | 3 | I2 |
| I17 | Web: dimensions page, global dimensions panel, default dimensions on records | DW5–DW7 | 2–3 | I2, I4 |
| I18 | Web: the correction screen from documents and account lines | DW8–DW10 | 3 | I10, I16 |
| I19 | Web: reports dimension picker, *Columns by*, G/L dimension columns | DW11 | 2–3 | I14, I15 |

I1–I8 make defaults usable by API and MCP. I9–I11 make corrections usable. I12–I15 can wait without touching
anything before them. The web increments follow their server parts.

## Questions for Villem

1. **May agents post dimension corrections, or only persons?** A correction moves no balance, only the analysis
   (management reporting by department or business line). General journals are person-only today (`journal.post`).
   **Recommendation:** persons only for now, as decided in decision 15 and built that way. An agent finds the lines,
   prepares the command and simulates it, and a person posts it. Revisit after a few months of use. If you prefer
   agents to post them, only decision 15 changes: the check is dropped and a reason stays required.
