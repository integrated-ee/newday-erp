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

**Status.** Draft by the spec agent for the orchestrator, 22 Dec 2026, revised after the `code-reviewer` round on PR
#827 (majors M1–M9 and minors 1–17, with the orchestrator's choices). Decisions marked [orchestrator] are the
orchestrator's; they are logged on #194 when this spec merges. The question at the end is
decided (22 Dec 2026). This spec amends approved specs and one ADR (*Amends*).

**Issues.** #404 (dimensions in daily use), #411 (`dimension.set-global`: schema and handler disagree). Related: #549
(replaceable rules, ADR 0041), #578 (API/MCP parity), #95 (standard reports; its spec leaves the dimension columns to
this one), #847 (follow-up: compensating commands take a corrected line's current dimensions).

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
  for DOMESTIC × SERVICES and DOMESTIC × GOODS.
- For order scenarios (DL12–DL15, DL20–DL23, VP7): the order posting setup `GOODS` of `docs/specs/orders.md` (GRNI 2110,
  SNI 1510, COGS 4010, price difference 4020) and the inventory setup `GOODS` (inventory 1500). `ITEM-1` is an
  average-cost item kept at location MAIN.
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
  (`src/NewDay.Modules.Finance/DimensionSetup.cs`, `DimensionHandlers.cs`). Codes are 1–20 characters of A–Z, 0–9,
  `.`, `-` and `_`. No rename, block or delete (`docs/system/components/Modules.Finance.md`, known limits).
- **Global slots.** `dimension.set-global` (`SetGlobalDimensions(CommandId, Global1..Global4)`, all `string?`, reason
  required, scope `setup.admin` through `dimension.*`) emits `dimension.global-set` with the four slots. The handler
  (`DimensionHandlers.cs` 54–92) skips null slots, refuses an unknown dimension (`dimension.not-found` on `global{n}`)
  or a dimension in two slots (`dimension.global-duplicate` on the later slot, rule `global-dimension-once`), and saves
  nothing when nothing changes.
- **Dimension sets.** A line's values are one canonical sorted list; its id is the first 63 bits of SHA-256 (ADR 0005
  item 6). The first use registers it (`dimension.set-registered` on `finance.dimension-set/{company}:{id}`).
  `DimensionSets.Resolve` (`DimensionSets.cs` 49–105) checks the values (`dimension.not-found`,
  `dimension.value-not-found`, `dimension.set-duplicate-dimension`). It fills the four slot columns from the global setup
  *as it is when the line posts*, so a line keeps the slot values of its day after a remap (month-end G18, year-end
  YE15a).
- **The ledger.** `JournalLine` carries `Dimensions(Global1..Global4, DimensionSetId)`
  (`src/NewDay.Kernel.Abstractions/Posting.cs`). `journal_line` stores `global_dim_1..4` and `dimension_set_id`
  (`src/NewDay.Kernel/Postgres/KernelSchema.cs` 141–145). It is append-only, enforced by triggers. `PostedEntry(Sequence,
  CommandId, Entry)` (`Posting.cs` 221) is what explain and report reads get; `IReadContext` has no read of a posted
  entry by sequence.
- **The balance projection** `account_period_balance` is keyed by company, account, month, the four slots and
  `closing` (`KernelSchema.cs` 414–420, 527), not by `dimension_set_id` (ADR 0029; balance-projection open question
  3). The design doc decided the opposite: "The balance projection's grain is company × ledger × account × fiscal month ×
  dimension_set_id … The four global dimensions are columns on it" (`docs/design/documents-reporting-migration.md`).
  The commit's write locks its rows in one key order (`JournalStore.AddToBalances`, `BalanceKey.Order` in
  `src/NewDay.Kernel/BalanceReads.cs`; BP40, BP41).
- **Where lines get dimensions.** Only from the line's own `dimensions` member: sales lines
  (`src/NewDay.Modules.Sales/SalesDocuments.cs` 40, resolved in `SalesLineChecks.cs` 51), purchase lines
  (`src/NewDay.Modules.Purchasing/PurchaseDocuments.cs` 27), general and recurring journal lines
  (`src/NewDay.Modules.Ledger/Journals.cs` 16), bank posting contra lines (`src/NewDay.Modules.Banking/BankPostings.cs`
  30), order lines (`src/NewDay.Modules.Orders/SalesOrderCommands.cs` 58, `OrderCommands.cs` 124), stock document
  offset lines (`src/NewDay.Modules.Inventory/InventoryCommands.cs` 296, 337, 465), projects (`Projects.cs`, a project's
  own list), contracts, manufacturing, CRM quotes. Receivables, payables, tax, bank and inventory lines carry none by
  design (Modules.Sales.md, Modules.Purchasing.md, bank-web BW12). **No master record has default dimensions.**
- **Who posts invoices.** `sales.post-invoice` is sent by people and agents, by contract billing
  (`Contracts/BillingHandlers.cs`, a contract line's dimensions copied onto the invoice line), by project billing
  (`Projects/BillingHandlers.cs`, the project's dimensions) and for a quote (`quoteId`: the CRM `InvoiceDefaulter` copies
  the quote's lines with their dimensions, `QuoteHandlers.cs` 332–355). `SalesLineChecks` checks the lines of invoices,
  standalone credit memos and the CRM quote commands alike, so a quote refuses what its invoice would (crm R28a–R28d).
- **Matched lines get no dimensions from the order.** The prefill reads `sales.shipped-not-invoiced` and
  `purchase.received-not-invoiced` give none (`OrderOperationsReads.cs` 483–517; a receipt's line has no account
  either). `sales.shipment-match` answers only the shipment date (`SalesSlots.cs` 22); `purchase.receipt-match` the
  accounts, the cleared value and the GRNI dimensions. So an invoice line made from a shipment has only what the caller
  typed. Shipments post SNI and receipts GRNI with the order line's dimensions. The matched invoice posts COGS with the
  invoice line's dimensions and SNI with the shipment line's (`ShipmentMatching.cs` 212, 257), GRNI with the receipt
  line's, and the price difference and its share to stock with the invoice line's (`ReceiptMatching.cs`).
- **Compensating commands copy the posted dimensions.** A credit memo takes each invoice line's
  (`InvoiceHandlers.cs` 594–600), the reversal of a credit memo the credit memo's, `journal.reverse` the journal's
  (G18), `bank-entry.reverse-posting` the posting's. A journal's and a bank posting's reversal keep the source's number;
  a credit memo has its own.
- **Corrections.** None. A wrong dimension on an invoice line can only be fixed by a reclass journal typed by hand.
- **Reads.** No dimension list, record, value list or lookup (`FinanceReadViews.cs`). Report and G/L filters take
  `dimension=CODE:VALUE` (`src/NewDay.Modules.Reporting/ReportingEndpoints.cs`, `RunReportQuery`, `GlDetailQuery`) and
  report definitions take a `DimensionFilter` per row and column (`ReportDefinitions.cs` 86–91). All of them are
  **global dimensions only**: `ReportService` maps the filter to today's slot, and a non-global dimension is refused
  `report.dimension-not-global` (reporting decisions 9 and 16: "dimension sets come with the projection"; R13, R28).
  Two values in one slot match nothing (`JournalLineQuery.SlotValues`). G/L detail lines (`GlDetailLine`) and an
  account's journal lines (`AccountJournalLineRow`, `AccountReads.cs`) carry no dimensions.
- **Web.** Line grids do not edit a list inside a line: `lines[].dimensions` is kept as `nested` and never shown
  (`web/src/api/adapt.ts` 385–390; `web/src/api/realContracts.test.ts` 83 "lines have … and no dimensions"). Nobody can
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
   the given slots into the stored ones, then checks as today (unknown dimension, a dimension in two slots). A
   dimension in two slots after the merge is reported on the slot the payload set, with the other slot in the args
   (`slot`); when the payload set both, on the later one, as today (GS3). Why not "left out means no global dimension"
   (the issue's first option): a partial payload would silently empty slots, and every report filtered by that
   dimension would change. Why not "required" (its second option): that is today's contract, and it makes a caller
   restate three slots to change one. A contract test pins that OpenAPI, the MCP tool, UI metadata and the reader agree
   (GS7). `dimension.global-set` is unchanged: it carries the four slots after the change.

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
3. **[orchestrator] Setting defaults is setup; a value posting is a person's control (review M6).** The command falls
   under `dimension.*` (scope `setup.admin`), like the dimensions themselves. A change that touches only *none*
   defaults (adding, changing or removing defaults whose value posting is *none* before and after) is master data,
   like `customer.update`: an agent may make it (the nine vendors of the case), and no reason is needed beyond the
   kernel's rule that an agent always gives one. A change that sets, changes or removes a default whose value posting
   is anything else is a *control change*: for some dimension the stored and the new default differ (added, removed,
   another value or another value posting) and either has a value posting other than *none*. A control change is
   person-only: an agent is refused `dimension.value-posting-person-only` (simulated too). A person must give the
   command's `reason`, else `dimension.value-posting-reason-required`; the reason is stored on the event. Why: a value
   posting refuses postings, so an agent that could lift it could post what the company forbade, and a control lifted
   without a reason leaves no trace of why. Why a member and not the kernel's reason rule: `[RequiresReason]` holds for
   every execution of a command, and this rule holds for some changes only (as `bank-import.reject` keeps its own
   reason). Each subject's record shows its defaults and offers the command (decision 21), so nobody needs the finance
   pages to change them.
4. **[orchestrator] Value posting as in Business Central: none, code mandatory, same code, no code.** *None* fills the
   value and checks nothing, so it needs a value (a *none* default without one would do nothing and is refused).
   *Code mandatory* requires some value of the dimension; a default value is optional and fills the line when it has
   none. *Same code* requires exactly the default value, which is required. *No code* forbids any value of the
   dimension, so it takes no value. The design doc already decides "Mandatory-dimension rules are validators"
   (architecture, Decisions: Dimensions).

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
   generic, so it comes last. *Same code* defaults are filled before the others, in the same order. A *no code* default
   from any subject keeps that dimension unfilled. With these two rules, two subjects of one line conflict only when
   their rules cannot both hold: two different *same code* values; *same code* and *no code*; *code mandatory* and *no
   code* (VP11). Then the posting is refused (VP5, VP11). A company that wants another order replaces the rule
   (decision 23).
7. **[orchestrator] Where defaults apply in this change, and from which subjects:**

   | Command | Lines | Subjects, in priority order |
   |---|---|---|
   | `journal.post`, `journal.post-recurring` | every line | account |
   | `bank-entry.post-to-account` | the contra lines | the command's customer or vendor; account |
   | `sales.post-invoice`, `sales.post-standalone-credit-memo` | the revenue lines | customer; for a line matched to a shipment, its item; the line's revenue account |
   | `purchase.post-invoice`, `purchase.post-standalone-credit-memo` | the expense lines and the lines matched to receipts | vendor; for a matched line, its item; the line's account, or for a matched line the price-difference account the match gives |
   | `sales.create-order`, `sales.change-order` | the order lines (stored on the order) | customer; item |
   | `purchase.create-order`, `purchase.change-order` | the order lines (stored on the order) | vendor; item |
   | `sales.create-quote`, `sales.update-quote`, `sales.issue-quote` | checked, not stored (decision 8a) | customer; the line's revenue account |

   **Whoever built the command (review M3).** Every line of `sales.post-invoice` and `purchase.post-invoice` goes
   through `LineDimensions`, whether a person, an agent, a contract's billing (`contract.run-billing`,
   `contract.bill-period`), a project's billing, a quote (`quoteId`) or a shipment or receipt match built it. The values
   the builder put on the line are the line's own and win: a contract line's, a project's, a quote line's (DL24, DL25).

   **Copies of posted lines get no defaults.** A credit memo of an invoice, the reversal of a credit memo, a journal's
   or a bank posting's reversal and a correction copy the values their source line was posted with (decisions 14 and
   18a). Shipments and receipts take the order line's stored values, as today. A recurring journal template keeps the
   values it was given; defaults fill its lines, and value postings check them, when they post (*Known limits*). Lines
   that carry no dimensions by design (receivables, payables, tax, bank, inventory valuation) stay without. Stock
   documents, projects, contracts, manufacturing and quotes keep their own values on their own records: *Not in this
   change*.

7a. **[orchestrator] Matched lines carry the order line's values as their own (review M2).** An invoice line that
   names a shipment line (`shipmentNo`, `shipmentLineNo`) or a receipt line (`receiptNo`, `receiptLineNo`, or a
   landed-cost charge's `chargeReceiptNo`, `chargeReceiptLineNo`) takes that line's values, which are the order line's
   as stored when it shipped or was received, for every dimension the payload does not name. The payload's own values
   win. Defaults then fill only the dimensions neither names. So:
   - the prefill reads `sales.shipped-not-invoiced` and `purchase.received-not-invoiced` put those values into each
     row's `dimensions`, so the form shows them and a person can change them;
   - `sales.shipment-match` and `purchase.receipt-match` answer them too, with the line's item, for a caller that sends
     none (the slots' answers gain `Values` and `ItemNo`; Orders reads the values of the shipment line's SNI set or the
     receipt line's GRNI set);
   - the posting rules of `orders.md` stay: COGS takes the invoice line's values and SNI the shipment line's (#194, O2
     decision 6); GRNI takes the receipt line's, and the price difference and its share to stock the invoice line's.
     SNI and GRNI therefore clear per set (INV11), and the revenue, COGS and price difference follow the invoice line
     (DL20–DL23).

   Why the order line's values and not only defaults: the order line was resolved with the customer's or vendor's and
   the item's defaults when it was made, and it is what the person agreed with the customer; defaults of the invoice
   day would otherwise move a shipped order's revenue to another business line.

8. **[orchestrator] One finance helper does it for every family:** `LineDimensions.Resolve`. It reads the subjects'
   defaults, asks the rule (decision 23), resolves the set as today (`DimensionSets.Resolve`: slots from today's global
   setup), then checks the value postings (decision 9). The callers that call `DimensionSets.Resolve` for these
   families call it instead; for sales lines that is `SalesLineChecks`, shared by invoices, standalone credit memos and
   quotes. The defaults it reads are recorded reads: a `dimension.set-defaults` that commits between a posting's phases
   reruns the posting (K7). **Error fields (review minor 5).** An error on a value the payload sent names its index
   there (`lines[i].dimensions[j]`). A value that came from a default, an order line or a provider has no index in the
   payload, and the merged list is sorted by code: its error is on `lines[i].dimensions`, with the dimension, the value
   and its source in the args (`source`: `customer:cA`, `shipment:SH-1/1`, `rule`).

8a. **[orchestrator] Quotes are checked the same way (review M3).** `SalesLineChecks.Check` calls
   `LineDimensions.Resolve` with the customer and the line's revenue account, so `sales.create-quote`,
   `sales.update-quote` and `sales.issue-quote` (which checks a draft's lines again: crm R28b) refuse a line exactly
   as its invoice would (unknown values, a provider's result, value postings; VP10). `sales.revise-quote` takes no
   lines. The quote stores the line's own values as today. The invoice made from it resolves them again when it
   posts, with the defaults of that day (DL25).

9. **[orchestrator] Value postings are validators on the final set, after any rule provider.** For each subject of the
   line and each of its defaults with a value posting: *code mandatory* needs the dimension in the set; *same code*
   needs the dimension with that value; *no code* needs the dimension absent. A breach refuses the command on the line's
   `dimensions` field; each breach is one error, in source order (party, item, account), then by dimension code. A
   bound provider cannot get round them: they are the company's own controls, changed through `dimension.set-defaults`
   (decision 3). They are not retroactive (VP9). They check only lines that go through `LineDimensions`, so a value
   posting on an account that only takes lines without dimensions (receivables, VAT) has no effect (VP8, *Known
   limits*).

### Corrections

10. **[orchestrator] A dimension correction is a zero-net reclass of the corrected line, never an edit.**
    `journal.correct-dimensions` takes a list of posted lines (entry sequence and line index, the ids explain and the
    account's lines use) with the full new values of each. For each line it posts two lines on the line's account. The
    first takes the line's *current* dimensions exactly as stored (the four slot values and the set id) with the
    opposite amount. The second takes the new dimensions with the line's amount. Both keep its ledger and earlier-sale
    mark and carry its tax date: the source line's own, else its entry's posting date, as `JournalEntry.Reverse` does
    (review minor 3), so a report by tax date never sees the correction move. The source amount is negated on the first
    line and kept on the second. Every account, party and ledger balance stays as it was, because each pair nets to zero
    on one account. The analysis moves from the old set to the new one. The posted entry's rows are never updated or
    deleted (the append-only triggers would refuse it). The correction is an entry of its own, with its own number
    (`DC-n`) and kind `ledger.dimension-correction`, and its event names every line it corrects. **It moves journal
    lines, not document lines (review minor 13):** the invoice's own lines (`sales.invoice-posted`, the invoice record,
    and what credit memos copy from them) keep the values they were posted with. An invoice posts one revenue line per
    account and set, so its document lines with the same account and values are one journal line and move together.
    Why not rewrite `global_dim_*` or `dimension_set_id` in place, as Business Central's "Correct Dimensions" does:
    posted entries are immutable (design rule 4). Why not reverse the whole entry and post it again: that would touch
    receivables, tax and the party's open items, which have nothing to do with the analysis.
11. **[orchestrator] The current dimensions of a posted line** are the new dimensions of its last correction that has
    not been reversed, else the dimensions it was posted with. They are kept per document number on stream
    `ledger.document-dimensions/{company}:{documentNo}` (`#{sequence}` for an entry without a number), one entry per
    corrected line. Reading that stream serialises the corrections of one document: of two concurrent corrections of a
    line the second reruns and reverses what the first posted (DC17). The compensating commands' warning reads the same
    stream (decision 18a). The first line of a correction copies the current dimensions verbatim, never rebuilt from
    today's global setup. So a correction always cancels exactly what the projection holds, also after a remap (DC6).
12. **[orchestrator] Which lines can be corrected: the lines a general journal could have posted.** The line's account
    allows direct posting and is not a control account. The line names no party, stock or cost object. Its entry is
    not a closing entry, and not a correction or the reversal of one (correct the source line again instead: DC11).
    Lines of receivables, payables, VAT, inventory and WIP have subledgers whose per-dimension analysis this change
    does not cover. A correction of such a line would show up as two extra lines in a customer's statement or an
    item's value. A blocked account can be corrected: the correction changes no balance.
13. **[orchestrator] Posting date (review minor 4).** Left out, each corrected line posts on its own posting date when
    that date's period accepts the command, else on the first later date that does
    (`PeriodCalendar.FirstOpenOnOrAfter`, as `JournalEntry.Reverse` advises and `journal.reverse` does: year-end YE42).
    This is the design doc's "Correcting a closed period: the G/L reversal posts in the first open period and is linked
    to the original": the analysis of the closed period stays as it was, and the open period carries the
    move. The command then posts one entry per date, all under the one number, and the event gives each line's source
    date and posting date. With no later date that accepts it, a line is refused `period.closed` (`lines[i]`). Given,
    every line of the command posts on that date, in one entry. A date whose period does not accept the command is
    refused `period.closed` (`postingDate`, whose next step names the first open date). A date before a corrected line's
    own posting date is refused `journal.correction-before-source` (`postingDate`), as `journal.reverse` refuses
    `journal.reverse-before-posting`. A soft-closed period follows its list of commands. The form shows the dates the
    simulation chose.
14. **[orchestrator] The new values are exactly what the command says.** No defaults are merged; an empty list
    removes every value. They are checked like any line's values (dimensions and values exist, one value per
    dimension) and against the *account's* value postings. A line whose new set equals its current set is refused,
    so the person sees the line was already right.
15. **[orchestrator] Persons only, reason required, ledger scope; an agent builds the payload (review M5).** Like
    `journal.post-recurring` (an agent's `journal.post` waits for a person since
    [agent-journals](agent-journals.md), #1105), the correction and its reversal refuse agents with `journal.person-only` (rule
    `journal-by-a-person`) before any other check, executed or simulated (month-end G52): nothing is posted, no number
    is drawn, and no error about the lines is returned. An agent's part is to find the lines
    (`journal.dimension-line-list` is agent-visible) and build the payload. It hands the payload to a person as a link to the correction screen with
    the lines and their new values in the address (decision 26). The person checks it, gives the reason, simulates and
    posts. The commands are named `journal.*`, so scope `ledger.post` covers them (`ScopeCatalog.cs` 256–257).
    Whether an agent may later propose a correction through the review queue is looked at again after some months of
    use (Q1).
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
    each of the correction's entries with `JournalEntry.Reverse` (dimensions verbatim, each line's tax date kept) under
    the same number. The entry keeps the kind `ledger.dimension-correction`, as `Reverse` keeps every entry's kind (ADR
    0044; review minor 2); the event `ledger.dimension-correction-reversed` tells the reversal apart. Left out, the
    date is each entry's own, or the first open date after it when its period does not accept the command (decision
    13); a given date applies to every entry. The lines' current dimensions go back to what they were. Only the latest
    correction of each of its lines can be reversed (`journal.correction-superseded` names the later one), and only
    once.

18a. **[orchestrator] Compensating commands keep today's behaviour and warn (review M4).** A credit memo of an invoice
    (`sales.post-credit-memo`, `purchase.post-credit-memo`), the reversal of a credit memo (`sales.reverse-credit-memo`,
    `purchase.reverse-credit-memo`), `journal.reverse` and `bank-entry.reverse-posting` copy the dimensions their source
    lines were posted with. So the credit or reversal of a corrected line lands on the old values, and the analysis is
    off by its amount until that document's line is corrected too (DC19). Each of the six commands is accepted with the
    warning `dimension.source-corrected` when the source document has a line with a live correction (one not
    reversed): field the member that names the source (`invoiceNo`, `creditMemoNo`, `journalNo`, `entryId`), args the
    document number and the correction numbers (command-warnings B1: documents by number only). How the modules learn
    it: Sales and Purchasing depend on Finance only, and Banking does not depend on Ledger, so Finance declares a module
    slot `finance.document-corrections` (document number → its lines with a live correction), chained from "none" like
    `sales.shipment-match`, so that no ledger module means no warning. Ledger provides it from the document stream
    (decision 11). The read is recorded: a correction that commits between a credit memo's phases reruns the credit
    memo. The correction screen lists a document's credit memos with it (decision 20), so a person corrects both in one
    command. Taking the current dimensions instead is follow-up #847.

19. **[orchestrator] Handlers read a posted entry by sequence (review M1):** `IReadContext.PostedEntryAt(long
    sequence)` returns the kernel's existing `PostedEntry(Sequence, CommandId, Entry)` (`Posting.cs` 221), the record
    explain and `JournalLineQuery.MatchesEntry` already use; no second record is made. It filters by company: an entry
    of another company (of the same tenant or not), or a sequence not committed, reads as null, exactly like a sequence
    never used, so a handler cannot tell another company's entry from a gap. Posted entries are immutable, so the read
    needs no conflict check. Entries posted by earlier steps of the same plan have no sequence yet and read as null
    (*Known limits*). ADR 0060 records the read (decision 22).

### Reads, reports and the projection

20. **[orchestrator] Dimension reads.** `dimension.list` (code, name, global slot), the record `dimension` (with its
    values and where it is a default), `dimension.value-list`, and the lookups `dimension` and `dimension-value` (the
    latter filtered by `dimension`). Add `dimension.default-list` (filters `dimension`, `account`, `customer`, `vendor`,
    `item`) and `journal.dimension-line-list`: a document's lines, or one entry's line, with their current dimensions and
    whether they can be corrected. For a document it also lists the lines of the documents that credit it under their
    own numbers (an invoice's credit memos), after its own, each row with its document number (review M4). Ledger learns
    them from a Finance module slot `finance.document-credits` (document number → the numbers of the documents that
    credit it), to which Sales and Purchasing each add their credit memos. A reversal shares its source's number, so it
    is listed anyway. All reads are paged (paged-read-models) and generated to REST and MCP (#578).
    `DimensionValueRef.Dimension` references the `dimension` lookup. `DimensionValueRef.Value` references
    `dimension-value` with the lookup filter `{ dimension: "$dimension" }`. `SetGlobalDimensions.Global1..4` reference
    `dimension`.
21. **[orchestrator] Subjects' records show and change their defaults.** The account (Finance), customer (Sales),
    vendor (Purchasing) and item (Inventory) records gain the fields `defaultDimensions` (dimension, value, value
    posting) and `defaultDimensionsVersion`, read from finance (each module already depends on finance). They gain the
    action *Default dimensions* (`dimension.set-defaults`, prefilled `subjectKind` = `=customer` …,
    `subjectId` = `$self`, `defaults` = `defaultDimensions`, `expectedVersion` = `defaultDimensionsVersion`).
22. **[orchestrator] Reports and the G/L filter through dimension sets, for any dimension (amends reporting decisions
    9 and 16 and the projection's key; ADR 0060 amends ADR 0029; review M8).**
    - **The key.** `account_period_balance` gains `dimension_set_id`: key (company, account, period, global_dim_1..4,
      dimension_set_id, closing), unique `NULLS NOT DISTINCT`, the design doc's grain. The slot columns stay as posted.
      `PeriodBalance` rows carry the set id; `LedgerBalances` nets per account, slots and set id.
    - **Lock order.** The projection's write stays the last statement of the commit's batch and lists its keys in one
      total order: account, month, the four slots (null first, UTF-8 byte order), the set id (ascending), the closing
      mark (false first). `BalanceKey` and `BalanceKey.Order` gain the set id in that place in both kernels, so two
      commits that touch the same rows still lock them in the same order and neither deadlock nor lose an update (ADR
      0029 item 1; BP40 and BP41 run again with several sets per key: DP11).
    - **Migration 21** (kernel schema 21), written to run again like migrations 8 and 15. It adds
      `dimension_set_id bigint NOT NULL DEFAULT 0` when missing (a constant default: no rewrite), then drops the unique
      constraint and adds it with the new key. When any primary-ledger line has a non-zero set id, it refills the
      projection from the journal grouped by the full key (`DELETE`, then `INSERT … SELECT … GROUP BY` with
      `l.dimension_set_id` and `e.closing`); a database without one has set-0 rows only and is not rewritten. This
      runs in the migration's transaction under its lock, like migrations 8 and 15, so two kernels starting together
      fill it once (BP32). Migrations only run upwards: a database taken back below migration 8 (as YEE9 does) runs the
      refills of 8 and 15 again, which know no set id, and then 21's, so it ends right. Taken back to 14, migration 15
      would add its narrower constraint over rows that differ only by set id, and that fails. So migration 15 gains a
      guard: when the projection has a `dimension_set_id` column with a non-zero value, it empties the projection
      before it replaces the constraint, and 21 refills it (DP13). As ADR 0029 item 7 says, every kernel of the release
      before is stopped first, or `RebuildAccountBalancesAsync` (grouping by the new key) runs afterwards: an old
      kernel adds its lines to the set-0 rows. The in-memory kernel's projection and `Replay()` use the new key.
    - **The set-filter index.** Migration 21 also creates `journal_line_dimension_set ON journal_line (dimension_set_id)
      WHERE dimension_set_id <> 0`, a partial index like migration 14's cost-object index; `journal_line` is not
      changed and stays append-only. A set-filtered line read (G/L detail, partial months, `JournalLineQuery`) can start
      from the matching sets' lines instead of the account's whole range.
    - **The set filter and the empty filter.** `JournalLineQuery` and `PeriodBalanceQuery` gain `DimensionSets`
      (`IReadOnlyList<long>?`): null does not filter; a list keeps the lines and rows whose set id is in it; **an empty
      list matches nothing**. Reporting turns each `CODE:VALUE` filter into the sets that hold that value (decision
      22a) and intersects the filters. A value that no set holds, or filters that no set satisfies together (two values
      of one dimension; `DEPT:ADMIN` and `LINE:SIDE` never used together), give the empty list, so the report shows
      0.00, never the unfiltered totals (DP12), as today two values in one slot match nothing. The set filter replaces
      the slot filter.
    - **Read cost.** A balance reads one row per month and key (ADR 0029, consequences). With the set id in the key an
      account has one key per (slots, set) it was posted with, so a balance over M months reads at most M × S rows (S =
      the sets used on the account in those months; up to twice that with closing rows), never more than its lines,
      plus its partial months' lines. Ten years with 40 sets on one account is 4,800 rows (DP10). A company that posts
      thousands of sets to one account reads that many rows per month (*Known limits*).
    - So a dimension made global later filters and shows on the lines posted before (the backfill #404 asks for). The
      projection is rebuilt once, by the migration, and no `dimension.set-global` needs a rebuild afterwards:
      remapping the slots changes no report number (INV8). "Global" now decides which dimensions the G/L shows as
      columns by default and which slot columns new lines store.
    - **The year-end close carries the set id (amends year-end decision 3), in the same increment as the key (review
      M9).** The close posts one closing line per account, slots *and* set id, with the slots still copied verbatim
      (YE15a holds), so a set filter finds closing lines. It reads `LedgerBalances`, which returns rows per set once the
      key has the set id; with the key alone it would post one line per set, each with set id 0, and break YE15, YE87,
      YE90 and YEE2 (`YearEndHandlers.cs` 165–175).
    - G/L detail lines and an account's journal lines carry the line's dimension values (from its set). The web shows
      one column per global dimension with the value from the set (DW11).

22a. **[orchestrator] The sets that hold a value come from a list index over the set streams (ADR 0015; review M7).**
    Finance registers the list index `finance.dimension-set-values` over category `finance.dimension-set` (the
    per-set streams, state `DimensionSetState`). For each value of a registered set it has one entry: partition
    `{company}:{dimension}`, sort key `{value}:{setId}`, the set id zero-padded to 19 digits so ids sort as numbers
    (codes hold no `:`). The entries are written synchronously in the commit that registers the set (ADR 0015 item 2),
    once: a set's values never change, so its entries never move. "The sets with LINE = SIDE" is one prefix read of the
    partition `{company}:LINE` at `SIDE:`; "each set's LINE value" (`columnsBy`) is the whole partition. Why not one row
    per dimension mapping sets to values: that row would grow with every set and be written by every commit that
    registers one, a hot row that serialises postings. On an existing database the kernel builds the index once from
    the stored set streams on its first start (ADR 0015 item 4). INV10 pins it.

22b. **[orchestrator] `columnsBy` splits a report's columns by one dimension (review minor 11):** the "P&L per
    business line" of #404, for any report definition. `GET /reports/run/{code}` and `run_report` gain `columnsBy` (a
    dimension code, global or not). The run first finds the values to show: the values of that dimension with a
    non-zero amount cell in any column, in code order, then "No {CODE}" when the lines without a value of it have a
    non-zero cell. Every column of the definition, formula columns included, becomes one column per such value, then
    the "No" column, then the column itself as the total. So:
   - **Codes.** A split column's code is `{column}:{value}`, and the "No" column's is `{column}:~` (`~` is in no code).
     It carries `split: { column, dimension, value }`, `value` null for the "No" column. Its label is "{label} ·
     {value}" or "{label} · No {CODE}" / "{label} · {CODE} puudub".
   - **Formulas.** A formula row computes in every column, split ones included, from that column's cells. A formula
     column F splits too: `F:v` is F's formula over the operands' `v` columns, and F over the totals.
   - **Explain.** A split cell's query carries the run's, row's and column's filters plus `CODE:value`; a "No" cell's
     query carries `withoutDimension: CODE` (the lines whose set holds no value of it, set 0 included). Explaining a
     cell lists exactly the lines it sums.
   - **The balance check** is computed on the total columns only. A split column is never listed as unbalanced: a
     balance sheet per value does not balance, because receivables, payables and VAT carry no dimensions.

### The rule

23. **[orchestrator] Which values a line gets is a replaceable rule, `finance.line-dimensions`** (#549, ADR 0041). The
    built-in is decisions 5 and 6. A company can bind a provider. The line's own values (the payload's, and for a
    matched line the order line's) are the external path, and a provider can add to them but never drop them. The
    value postings (decision 9) and the slot columns are not part of the rule. Details are in *Replaceable rules*.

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
    `journal.dimension-line-list`; lines that cannot be corrected are shown greyed with the reason. A line that matches
    several reasons is shown with the first, in the order of `NotCorrectable` (Model). Each correctable line has a *New
    dimensions* editor. *Set for all lines* puts one dimension value into every correctable line's new set. The screen
    has posting date (empty: each line's own date, or the first open date when its period is closed) and reason
    fields, *Simulate* and *Post*. Only changed lines are sent. **The address carries an agent's payload (decision
    15):** `documentNo` (repeatable) or `sequence` and `line` choose the lines; `set=CODE:VALUE` (repeatable) applies
    *Set for all lines* on opening; `new={sequence}:{line}:{CODE}={VALUE},{CODE}={VALUE}` (repeatable) prefills one
    line's new set (nothing after the last colon: no values); `postingDate` prefills the date. The reason and the
    description are never in the address.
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
public sealed record SetDefaultDimensions(
    Guid CommandId,
    [Label("en", "Subject kind"), Label("et", "Objekti liik")] DimensionSubjectKind SubjectKind,
    [Label("en", "Subject"), Label("et", "Objekt")] string SubjectId,
    [Label("en", "Default dimensions"), Label("et", "Vaikedimensioonid")] IReadOnlyList<DefaultDimension> Defaults,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null,
    [Label("en", "Reason"), Label("et", "Põhjus"), AgentVisible(TrustReasons.CompanyText),
     Hint("en", "Required when a value posting other than None is set, changed or removed."),
     Hint("et", "Kohustuslik, kui määrad, muudad või eemaldad väärtuse reegli, mis pole Puudub.")] string? Reason = null) : Command(CommandId);

[ContractName("dimension.defaults-set")]
public sealed record DefaultDimensionsSet(DimensionSubjectKind SubjectKind, string SubjectId, IReadOnlyList<DefaultDimension> Defaults,
    [property: AgentVisible(TrustReasons.CompanyText)] string? Reason = null) : Event;

// stream finance.dimension-defaults/{company}:{kind}:{id}; Defaults sorted by dimension code
public sealed record DimensionDefaultsState(DimensionSubjectKind SubjectKind, string SubjectId, IReadOnlyList<DefaultDimension> Defaults, long Version);

public static class FinanceSlots
{
    // The rule (decision 23): a company-bindable decision rule.
    public static readonly ProviderSlot<LineDimensionsRequest, LineDimensionsResult> LineDimensions =
        ProviderSlot.Chained<LineDimensionsRequest, LineDimensionsResult>("finance.line-dimensions", LineDimensionRules.BuiltIn, LineDimensionRules.Check);

    // Module slots (decisions 18a, 20), chained from "none" like sales.shipment-match; not company rules.
    public static readonly ProviderSlot<DocumentCorrectionsRequest, DocumentCorrections> DocumentCorrections =
        ProviderSlot.Chained<DocumentCorrectionsRequest, DocumentCorrections>("finance.document-corrections", _ => Finance.DocumentCorrections.None);   // Ledger provides
    public static readonly ProviderSlot<DocumentCreditsRequest, DocumentCredits> DocumentCredits =
        ProviderSlot.Chained<DocumentCreditsRequest, DocumentCredits>("finance.document-credits", _ => Finance.DocumentCredits.None);                  // Sales and Purchasing add theirs
}

/// <param name="Command">The posting command's contract name, e.g. sales.post-invoice.</param>
/// <param name="Line">The line's own values: the payload's, and for a matched line the order line's (empty for none).</param>
/// <param name="Sources">Every subject of the line in priority order (party, item, account), each with its defaults (possibly none).</param>
[ContractName("finance.line-dimensions-request")]
public sealed record LineDimensionsRequest(CompanyId Company, string Command, IReadOnlyList<DimensionValueRef> Line, IReadOnlyList<SubjectDefaults> Sources) : IRuleRequest;
public sealed record SubjectDefaults(DimensionSubjectKind Kind, string Id, IReadOnlyList<DefaultDimension> Defaults);

[ContractName("finance.line-dimensions-result")]
public sealed record LineDimensionsResult(IReadOnlyList<DimensionValueRef> Values);

public sealed record DimensionSubject(DimensionSubjectKind Kind, string Id);
/// <param name="Matched">For a matched line: the shipment or receipt line's values and its source, e.g. shipment:SH-1/1.</param>
public sealed record LineDimensionInput(string Command, IReadOnlyList<DimensionValueRef>? Line, DimensionSubject? Party, string? Item, string? Account,
    IReadOnlyList<DimensionValueRef>? Matched = null, string? MatchedSource = null);
public static class LineDimensions
{
    /// The line's dimensions: own values (payload, then matched), rule, then DimensionSets.Resolve, then the value
    /// postings; errors on `field` (decision 8).
    public static DimensionResolution Resolve(CompanyId company, LineDimensionInput input, string field, IReadContext reads);
}

public sealed record DocumentCorrectionsRequest(string DocumentNo);
public sealed record LiveCorrection(long Sequence, int Line, string Account, string CorrectionNo);
public sealed record DocumentCorrections(IReadOnlyList<LiveCorrection> Lines) { public static DocumentCorrections None { get; } = new([]); }
public sealed record DocumentCreditsRequest(string DocumentNo);
public sealed record DocumentCredits(IReadOnlyList<string> DocumentNos) { public static DocumentCredits None { get; } = new([]); }

// Reads (FinanceReadNames): Dimension = "dimension" (record and lookup), DimensionValue = "dimension-value" (lookup),
// DimensionList = "dimension.list", DimensionValueList = "dimension.value-list", DimensionDefaultList = "dimension.default-list"
public sealed record DimensionRow(string Code, [property: AgentVisible(TrustReasons.CompanyText)] string Name, int? GlobalSlot);
public sealed record DimensionValueRow(string Dimension, string Code, [property: AgentVisible(TrustReasons.CompanyText)] string Name);
public sealed record DimensionDefaultRow(string Id /* {kind}:{id}:{dimension} */, DimensionSubjectKind SubjectKind, string SubjectId,
    string Dimension, string? Value, DimensionValuePosting ValuePosting);
// List index finance.dimension-set-values over category finance.dimension-set (decision 22a):
// one entry per value of a set; partition {company}:{dimension}, sort key {value}:{setId, 19 digits}.

// NewDay.Modules.Sales — SalesSlots.cs (changed, decision 7a): the shipment line's values and item
public sealed record ShipmentMatch(int Index, DateOnly ShipmentDate, IReadOnlyList<DimensionValueRef> Values, string ItemNo);
// NewDay.Modules.Purchasing — PurchasingSlots.cs (changed): the receipt line's values and item
public sealed record ReceiptMatch(int Index, string ProductGroup, string GrniAccount, string PriceDifferenceAccount, decimal Cleared,
    Dimensions GrniDimensions, IReadOnlyList<DimensionValueRef> Values, string ItemNo);
// NewDay.Modules.Orders: the rows of sales.shipped-not-invoiced and purchase.received-not-invoiced fill Dimensions with the same values.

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
    [Label("en", "Description"), Label("et", "Kirjeldus"), AgentVisible(TrustReasons.CompanyText)] string? Description = null) : Command(CommandId);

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
public sealed record DimensionsCorrected(string No, [property: AgentVisible(TrustReasons.CompanyText)] string Description, IReadOnlyList<CorrectedLine> Lines) : Event;

[ContractName("ledger.line-dimensions-changed")]     // stream ledger.document-dimensions/{company}:{documentNo} (decision 11)
public sealed record LineDimensionsChanged(long Sequence, int Line, string CorrectionNo, Dimensions From, Dimensions To, bool Reversal = false) : Event;

[ContractName("ledger.dimension-correction-reversed")]
public sealed record DimensionCorrectionReversed(string No, DateOnly? PostingDate) : Event;

public sealed record DimensionCorrectionState(DimensionsCorrected Correction, bool Reversed);
public sealed record CorrectedLineState(long Sequence, int Line, IReadOnlyList<LineDimensionsChanged> Changes); // a reversal pops; current = last To
public sealed record DocumentDimensionsState(string DocumentNo, IReadOnlyList<CorrectedLineState> Lines);

// LedgerNumberSeries (Journals.cs) gains: public const string DimensionCorrection = "DC";

// Read journal.dimension-line-list (LedgerReadNames.DimensionLines); filters documentNo, or sequence + line
public sealed record DimensionLineRow(string Id /* {sequence}:{line} */, long Sequence, int Line, DateOnly PostingDate,
    string? DocumentNo, string Account, [property: AgentVisible(TrustReasons.CompanyText)] string? AccountName, decimal Amount,
    IReadOnlyList<DimensionValueRef> Dimensions, string? CorrectedBy, bool Correctable,
    string? NotCorrectable /* the first that applies: closing | correction | party | stock | cost-object | control-account | no-direct-posting */);

// NewDay.Kernel.Abstractions (changed)
public interface IReadContext { /* … */ PostedEntry? PostedEntryAt(long sequence); }
// PostedEntry(long Sequence, Guid CommandId, JournalEntry Entry) exists (Posting.cs 221); the read returns it, company-filtered.
// JournalLineQuery(…, IReadOnlyList<long>? DimensionSets = null); PeriodBalanceQuery(…, IReadOnlyList<long>? DimensionSets = null)
//   null: no filter; []: matches nothing.
// PeriodBalance(…, bool Closing = false, long DimensionSetId = 0); LedgerBalances rows per account, slots and set id.
// NewDay.Kernel: BalanceKey(…, long DimensionSetId, bool Closing); BalanceKey.Order = account, month, slots, set id, closing.
// NewDay.Modules.Ledger: YearEndClosingLine(…, long DimensionSetId).

// NewDay.Modules.Reporting (changed)
// RunReportQuery(…, string? ColumnsBy); GlDetailLine(…, IReadOnlyList<DimensionValueRef> Dimensions)
// ReportResultColumn(…, ColumnSplit? Split = null); public sealed record ColumnSplit(string Column, string Dimension, string? Value); // Value null: "No {Dimension}"
// CellQuery(…, string? WithoutDimension = null)
// NewDay.Modules.Finance AccountJournalLineRow(…, long Sequence, int Line, IReadOnlyList<DimensionValueRef> Dimensions)
```

Records gain (decision 21): `defaultDimensions: DefaultDimension[]`, `defaultDimensionsVersion: long` on the account,
customer, vendor and item record views, and the action *Default dimensions* / *Vaikedimensioonid*. Every text member
the agent-redaction rule matches (AR2a: `Name`, `Description`, `Reason`, `AccountName`) is marked
`[AgentVisible(TrustReasons.CompanyText)]` (review minor 15).

## Errors

New codes unless marked "existing". Every error has the stable code, the field, the rule and a suggested next command.

| Code | Field | Rule | Suggests |
|---|---|---|---|
| `dimension.not-found` (existing) | `global{n}`, `defaults[i].dimension`, `lines[i].dimensions[j]` or `lines[i].dimensions` (decision 8) | as today | `dimension.create` |
| `dimension.value-not-found` (existing) | `defaults[i].value`, `lines[i].dimensions[j]` or `lines[i].dimensions` | `dimension-value-exists` | `dimension.create-value` |
| `dimension.set-duplicate-dimension` (existing) | `lines[i].dimensions[j]` | `dimension-once-per-set` | the same command, one value per dimension |
| `dimension.global-duplicate` (existing) | the slot the payload set (args `slot`: the other one) | `global-dimension-once` | `dimension.set-global` naming the other slot too |
| `account.not-found`, `customer.not-found`, `vendor.not-found`, `item.not-found` (existing) | `subjectId` | `subject-exists` | `account.create`, `customer.create`, `vendor.create`, `item.create` |
| `dimension.default-duplicate` | `defaults[i].dimension` | `dimension-once-per-subject` | `dimension.set-defaults` with the dimension once |
| `dimension.default-value-required` | `defaults[i].value` | `same-code-needs-value`, `none-needs-value` | `dimension.set-defaults` with a value |
| `dimension.default-value-not-allowed` | `defaults[i].value` | `no-code-without-value` | `dimension.set-defaults` without the value |
| `dimension.defaults-version-conflict` | `expectedVersion` | `version-current` | read `dimension.default-list` again |
| `dimension.value-posting-person-only` | `defaults[i].valuePosting`, or `defaults` (args `dimension`) for a removed default | `value-posting-by-a-person` | none (a person changes it) |
| `dimension.value-posting-reason-required` | `reason` | `value-posting-change-needs-reason` | `dimension.set-defaults` with a reason |
| `dimension.value-posting-mandatory` | `lines[i].dimensions` | `code-mandatory` | the same command with a value of the dimension |
| `dimension.value-posting-same-code` | `lines[i].dimensions` | `same-code` | the same command with the required value |
| `dimension.value-posting-no-code` | `lines[i].dimensions` | `no-code` | the same command without the dimension |
| `dimension.source-corrected` (a warning) | `invoiceNo`, `creditMemoNo`, `journalNo` or `entryId` | `compensation-uses-posted-dimensions` (args `documentNo`, `corrections`) | none; the next step reads "Correct this document's lines too" |
| `kernel.rule-result-invalid` (existing) | — | the slot's check | `rule-binding.set` (unbind or fix the provider) |
| `journal.line-not-found` | `lines[i].sequence` or `lines[i].line` | `line-exists` | read `journal.dimension-line-list` |
| `journal.line-not-correctable` | `lines[i]` | `correctable-line` (args: the reason) | none (*Known limits*) |
| `journal.correction-duplicate-line` | `lines[i]` | `line-once` | the same command with the line once |
| `journal.correction-of-correction` | `lines[i]` | `correct-the-source` | `journal.correct-dimensions` on the source line |
| `journal.correction-unchanged` | `lines[i].dimensions` | `dimensions-change` | none |
| `journal.correction-before-source` | `postingDate` | `correction-after-source` (args `date`: the line's posting date; `line`) | the same command with a later date, or without one |
| `journal.person-only` (existing) | — | `journal-by-a-person` | none (a person posts) |
| `period.closed` (existing) | `postingDate`; `lines[i]` when no later date accepts a line | as today | the same command with `postingDate` in an open period |
| `kernel.unknown-number-series` (existing) | — | as today | `countrypack.acknowledge-update` |
| `journal.correction-not-found` | `correctionNo` | `correction-exists` | none |
| `journal.correction-already-reversed` | `correctionNo` | `reverse-once` | none |
| `journal.correction-superseded` | `correctionNo` | `reverse-latest-first` (args: the later number) | `journal.reverse-dimension-correction` with the later number |
| `journal.reverse-before-posting` (existing) | `postingDate` | as today | the same command with a later date |
| `report.dimension-not-found`, `report.dimension-value-not-found` (existing) | as today; `columnsBy` | as today | `dimension.list` |

Messages name the subject by kind and id and the dimension, never a party's name: "Customer cA posts dimension LINE
only as SIDE." The warning names documents by number only: "SI-1 has dimension corrections (DC-1); this posting takes
the dimensions SI-1 was posted with." `report.dimension-not-global` is no longer raised (decision 22); the code stays in
the catalog.

## Scenarios

### 1. Global slots take a partial payload (#411)

- **GS1 — Left out keeps.** When `dimension.set-global { global2: "LINE" }` (reason "Business line analysis"). Then
  `dimension.global-set { global1: "DEPT", global2: "LINE", global3: null, global4: null }`.
- **GS2 — Null clears.** Given GS1. When `{ global1: null }`. Then `dimension.global-set { global1: null, global2:
  "LINE", global3: null, global4: null }`.
- **GS3 — A move needs both slots.** Given GS1. When `{ global1: "LINE" }`. Then refused `dimension.global-duplicate`
  on `global1`, the slot the payload set, with args `slot` 2: LINE would fill slots 1 and 2. With `{ global1: "LINE",
  global2: "LINE" }` the error is on `global2` (args `slot` 1), the later one, as today.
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
  [{ dimension: "LINE", value: "SIDE", valuePosting: "none" }], reason: null }` (version 1).
  `dimension.default-list?customer=cA` has one row.
- **DF2 — Replace, with controls.** Given DF1. When `defaults: [{ dimension: "LINE", value: "SIDE", valuePosting:
  "same-code" }, { dimension: "DEPT", valuePosting: "code-mandatory" }]`, `reason: "Side business is reported apart"`.
  Then version 2 with the two defaults sorted by dimension (DEPT, LINE) and the reason on the event.
- **DF3 — Clear.** Given DF2. When `defaults: []`, `reason: "Rules move to the accounts"`. Then version 3 with no
  defaults, and the list is empty.
- **DF4 — Nothing changes.** Given DF1. When the same list again. Then accepted, nothing saved.
- **DF5 — An account.** When `{ subjectKind: "account", subjectId: "4100", defaults: [{ dimension: "DEPT", value:
  "ADMIN" }] }`. Then `dimension.defaults-set` on `finance.dimension-defaults/{company}:account:4100`.
- **DF6 — Unknown subject.** Customer `c-none` → `customer.not-found` (`subjectId`), by the Sales validator. Vendor →
  `vendor.not-found`; item `NOPE` → `item.not-found`; account 9999 → `account.not-found`.
- **DF7 — Unknown dimension or value.** `[{ dimension: "REGION", value: "N" }]` → `dimension.not-found`
  (`defaults[0].dimension`). `[{ dimension: "LINE", value: "NOPE" }]` → `dimension.value-not-found` (`defaults[0].value`).
- **DF8 — One default per dimension.** `[{ LINE, SIDE }, { LINE, MAIN }]` → `dimension.default-duplicate`
  (`defaults[1].dimension`).
- **DF9 — A value where the rule needs one, none where it forbids one.** `[{ dimension: "LINE", valuePosting:
  "same-code" }]` → `dimension.default-value-required` (`defaults[0].value`, rule `same-code-needs-value`).
  `[{ dimension: "LINE" }]` (*none*, no value) → the same code with rule `none-needs-value`. `[{ dimension: "LINE",
  value: "SIDE", valuePosting: "no-code" }]` → `dimension.default-value-not-allowed` (`defaults[0].value`).
- **DF10 — Version.** Given DF2. When `expectedVersion: 1`. Then `dimension.defaults-version-conflict`
  (`expectedVersion`).
- **DF11 — Nine vendors in one plan (the case), by an agent.** When an agent runs a plan of nine
  `dimension.set-defaults` steps, one per vendor V1…V9, each `[{ LINE, SIDE }]` (value posting *none*, provenance
  reason "Business line of the side business"). Then nine `dimension.defaults-set` events in one commit. The plan's
  simulation writes nothing.
- **DF12 — On the subject's record.** Given DF1. Customer A's record has `defaultDimensions = [{ dimension: "LINE",
  value: "SIDE", valuePosting: "none" }]`, `defaultDimensionsVersion = 1` and the action *Default dimensions*,
  prefilled as in decision 21. The same holds on the vendor, item and account records.
- **DF13 — An agent changes *none* defaults freely.** Given DF1. An agent's `[{ LINE, MAIN }]` (no `reason`) is
  accepted: version 2.
- **DF14 — An agent cannot set or lift a control.** An agent's `[{ dimension: "LINE", value: "SIDE", valuePosting:
  "same-code" }]` for customer cA → refused `dimension.value-posting-person-only` (`defaults[0].valuePosting`), executed
  or simulated, with a `reason` or without. Given DF2, an agent's `[{ LINE, SIDE }]` (LINE made *none*, DEPT's control
  removed) → refused twice: on `defaults[0].valuePosting` (LINE) and on `defaults` (args `dimension` DEPT). Given DF2,
  an agent sending DF2's list again is accepted (nothing changes).
- **DF15 — A person gives a reason for a control.** Given DF1, a person sends DF2's list without `reason` → refused
  `dimension.value-posting-reason-required` (`reason`). Given DF2, changing DEPT's default to `{ DEPT, ADMIN,
  code-mandatory }` without a reason → the same refusal. Given DF1, `[{ LINE, MAIN }]` without a reason is accepted:
  no control changes.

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
  existing scenario of the families in decision 7 posts the same events and entries. Their audit records also hold the
  reads of the subjects' defaults streams and of the rule binding (*Amends*).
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
- **DL12 — Order lines: party and item.** Given DF1 and item ITEM-1 with `[DEPT=SALES]`. When `sales.create-order` SO-1
  for customer A, location MAIN, with one line ITEM-1, quantity 2, unit price 50.00, no dimensions. Then the order
  line's dimensions are `[DEPT=SALES, LINE=SIDE]`. `sales.change-order` adding a line without dimensions fills it the
  same way.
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
  Then refused `dimension.value-not-found` on `lines[0].dimensions` (args `dimension` LINE, `value` NOPE, `source`
  `rule`): the value has no index in the payload (decision 8).
- **DL19 — Simulate shows the filled values.** Simulating DL6 returns GJ-1's lines with `[DEPT=ADMIN]` on the 4100 line
  and writes nothing; simulating DL1 does the same for e1 line 1 with `[LINE=SIDE]`.
- **DL20 — The shipment takes the order line's values (today's rule).** Given DL12's SO-1, released, and ITEM-1 at
  MAIN with 10 on hand at 30.00. When `sales.post-shipment` SH-1 on 12 Nov 2026, both units. Then SH-1's entry:
  1510 +60.00 `[DEPT=SALES, LINE=SIDE]` (customer A as party) and 1500 −60.00 (stock reference, no dimensions).
- **DL21 — An invoice from the shipment, prefilled.** Given DL20. `sales.shipped-not-invoiced?customerId=cA` lists SH-1
  line 1 with `dimensions: [DEPT=SALES, LINE=SIDE]` beside its description, quantity 2, unit price 50.00 and product
  group GOODS (today it lists no dimensions). When `sales.post-invoice` on 13 Nov with that line as listed. Then the
  invoice's entry: 1200 +124.00 (customer A), 3000 −100.00 `[DEPT=SALES, LINE=SIDE]`, 2410 −24.00. The COGS entry
  (the invoice's number, 13 Nov): 4010 +60.00 `[DEPT=SALES, LINE=SIDE]` (the invoice line's) and 1510 −60.00
  `[DEPT=SALES, LINE=SIDE]` (the shipment line's), both with customer A as party. 1510 in `s(DEPT=SALES, LINE=SIDE)` is
  0.00.
- **DL22 — The order line's values are the line's own; defaults fill only what it did not name.** Given customer A
  without defaults; SO-2 for customer A with one line ITEM-1 2 × 50.00 `[DEPT=SALES]`, shipped as SH-2 (1510 +60.00
  `[DEPT=SALES]`); then customer A gets `[{ DEPT, ADMIN }, { LINE, SIDE }]`. When `sales.post-invoice` on 13 Nov names
  SH-2 line 1 (2 × 50.00, GOODS) with no `dimensions` (an API caller). Then 3000 −100.00 is `[DEPT=SALES, LINE=SIDE]`:
  DEPT is the shipment line's, the line's own, so customer A's DEPT=ADMIN does not replace it; LINE is customer A's
  default. The COGS entry: 4010 +60.00 `[DEPT=SALES, LINE=SIDE]` and 1510 −60.00 `[DEPT=SALES]` (the shipment's). With
  the line `[DEPT=ADMIN]` in the payload instead: 3000 and 4010 are `[DEPT=ADMIN, LINE=SIDE]`, and 1510 is still
  `[DEPT=SALES]`.
- **DL23 — A receipt and its matched invoice: GRNI, price difference and its share.** Given vendor V without defaults;
  PO-3 for vendor V with one line ITEM-1 10 × 10.00 at MAIN `[DEPT=ADMIN]`, issued; nothing of ITEM-1 on hand at MAIN;
  receipt GR-1 on 5 Nov (1500 +100.00 without dimensions; 2110 −100.00 `[DEPT=ADMIN]`, vendor V); then vendor V gets
  `[LINE=SIDE]`. `purchase.received-not-invoiced?vendorId=vV` lists GR-1 line 1 with `dimensions: [DEPT=ADMIN]` and no
  account. When `purchase.post-invoice` PI-2 on 20 Nov names GR-1 line 1, 10 × 11.00, with no `dimensions`. Then
  PI-2's entry: 2100 −136.40 (vendor V); 2110 +100.00 `[DEPT=ADMIN]` (vendor V; the receipt line's: cleared C);
  4020 +10.00 `[DEPT=ADMIN, LINE=SIDE]` (vendor V; the invoice line's: DEPT from the receipt line as its own, LINE from
  vendor V's default; difference D); 1310 +26.40. The share for stock still on hand (all 10 units: round(10.00 × 10 /
  10, 2) = 10.00), entry PI-2 on 20 Nov: 1500 +10.00 (ITEM-1/MAIN) and 4020 −10.00 `[DEPT=ADMIN, LINE=SIDE]` (vendor
  V). 2110 in `s(DEPT=ADMIN)` is 0.00. The matched line's account subject is 4020, the price-difference account the
  match gives (decision 7).
- **DL24 — A contract-billed invoice.** Given DF1 and contract C-1 for customer A from 1 Nov 2026, billed monthly in
  advance, with one line "Support" 1 × 200.00, SERVICES, `[DEPT=SALES]`. When `contract.bill-period { code: "C-1",
  periodStart: 2026-11-01, billingDate: 2026-11-01 }`. Then the invoice the billing posts through `sales.post-invoice`
  has 3000 −200.00 `[DEPT=SALES, LINE=SIDE]`: the contract line's value as the line's own and customer A's LINE. The
  contract's line keeps `[DEPT=SALES]`.
- **DL25 — An invoice made from a quote.** Given DF1 and quote Q-1 for customer A (2 Nov 2026) with one line
  "Consulting" 1 × 1,000.00, SERVICES, `[DEPT=SALES]`, accepted. When `sales.post-invoice { customerId: "cA",
  postingDate: 2026-11-10, lines: [], quoteId: Q-1 }`. Then the CRM defaulter copies the quote's line, and the
  invoice's 3000 line is −1,000.00 `[DEPT=SALES, LINE=SIDE]`. The quote's stored line keeps `[DEPT=SALES]`.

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
- **VP10 — Quotes are checked like invoices.** Given customer A with `[{ LINE, SIDE, same-code }]`. When
  `sales.create-quote` for customer A with a line `[LINE=MAIN]`. Then refused `dimension.value-posting-same-code`
  (`lines[0].dimensions`), as its invoice would be; `sales.update-quote` refuses it the same way. A draft saved with
  `[LINE=MAIN]` before customer A got the default is refused by `sales.issue-quote` the same way. A line without LINE
  is accepted and stored without it; the invoice made from the quote posts LINE=SIDE.
- **VP11 — Code mandatory and no code.** Given customer A with `[{ LINE, code-mandatory }]` and account 3000 with
  `[{ LINE, no-code }]`. When Invoice A1 without dimensions. Then refused `dimension.value-posting-mandatory`
  (`lines[0].dimensions`), naming customer cA. With the line `[LINE=MAIN]`: refused `dimension.value-posting-no-code`,
  naming account 3000. No line can post until one of the two changes (decision 6).
- **VP12 — A recurring template is checked when it posts.** Given a template whose 4100 line has no dimensions, saved
  before account 4100 got `[{ DEPT, code-mandatory }]`. Saving the template again unchanged is accepted (templates are
  not checked, *Known limits*). When `journal.post-recurring`. Then refused `dimension.value-posting-mandatory` on the
  template's line (`lines[0].dimensions`).

### 6. Correcting a posted line's dimensions

Given for §6–§7: Invoice A1 posted with the line `[DEPT=SALES]` (e1 line 1 = 3000 −1,000.00, `global_dim_1` SALES,
set `s(DEPT=SALES)`) and Invoice V1 with `[DEPT=ADMIN]` (e2 line 1 = 4000 +300.00, `s(DEPT=ADMIN)`). No defaults. A
person runs the commands.

- **DC1 — One line, on its own date.** When `journal.correct-dimensions { lines: [{ sequence: e1, line: 1, dimensions:
  [DEPT=SALES, LINE=SIDE] }] }`, reason "Customer A is side business". Then:
  - `dimension.set-registered` for `s(DEPT=SALES, LINE=SIDE)` (first use);
  - entry DC-1 on 10 Nov 2026, kind `ledger.dimension-correction`, description "Dimension correction":
    line 0 = 3000 +1,000.00 with e1 line 1's dimensions verbatim (`global_dim_1` SALES, `s(DEPT=SALES)`), text
    "DC-1 SI-1"; line 1 = 3000 −1,000.00, `global_dim_1` SALES, `s(DEPT=SALES, LINE=SIDE)`, text "DC-1 SI-1"; both
    with tax date 10 Nov (e1 line 1's own, else e1's posting date);
  - `ledger.dimensions-corrected { no: "DC-1", lines: [{ sequence: e1, line: 1, account: "3000", amount: -1000.00,
    sourcePostingDate: 2026-11-10, postingDate: 2026-11-10, documentNo: "SI-1", from: [DEPT=SALES], to: [DEPT=SALES,
    LINE=SIDE], … }] }`;
  - `ledger.line-dimensions-changed { sequence: e1, line: 1, correctionNo: "DC-1", from: (SALES, –, –, –,
    s(DEPT=SALES)), to: (SALES, –, –, –, s(DEPT=SALES, LINE=SIDE)) }` on `ledger.document-dimensions/{company}:SI-1`.

  Account 3000 in November is −1,000.00 before and after. DEPT=SALES in November is −1,000.00 before and after.
  LINE=SIDE in November goes from 0.00 to −1,000.00. No row of e1 changes.
- **DC2 — Several lines on their own dates.** When `lines: [{ e1, 1, [DEPT=SALES, LINE=SIDE] }, { e2, 1, [DEPT=ADMIN,
  LINE=SIDE] }]`. Then DC-1 has two entries. On 10 Nov: 3000 +1,000.00 `s(DEPT=SALES)` and 3000 −1,000.00
  `s(DEPT=SALES, LINE=SIDE)`. On 20 Nov: 4000 −300.00 `s(DEPT=ADMIN)` and 4000 +300.00 `s(DEPT=ADMIN, LINE=SIDE)`.
  There is one `ledger.dimensions-corrected` with both lines, and one `ledger.line-dimensions-changed` on each of the
  streams of SI-1 and PI-1.
- **DC3 — One posting date.** DC2 with `postingDate: 2026-12-01`. Then DC-1 is one entry on 1 Dec with the four lines;
  the 3000 lines carry tax date 10 Nov and the 4000 lines 20 Nov, their sources'. November's analysis is unchanged.
  December per account: 3000 LINE=SIDE −1,000.00, no LINE +1,000.00; 4000 LINE=SIDE +300.00, no LINE −300.00. The
  correction adds 0.00 to every account's December balance.
- **DC4 — A closed period moves to the first open date.** Given November closed. When DC1 without a date. Then DC-1
  posts on 1 Dec 2026, the first open date; its event gives `sourcePostingDate` 2026-11-10 and `postingDate`
  2026-12-01; November's analysis is unchanged. With `postingDate: 2026-11-10` instead → refused `period.closed`
  (`postingDate`), whose next step names 1 Dec 2026.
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
  (`lines[0].line`). An entry of another company of the same tenant reads as not found: `PostedEntryAt` returns null
  for it, as for a sequence never used.
- **DC10 — A line twice.** `[{ e1, 1, … }, { e1, 1, … }]` → `journal.correction-duplicate-line` (`lines[1]`).
- **DC11 — A correction's own line.** Given DC1. `{ sequence: DC-1's entry, line: 1, … }` →
  `journal.correction-of-correction` (`lines[0]`), suggesting the command on e1 line 1.
- **DC12 — Values are checked.** `[DEPT=SALES, LINE=NOPE]` → `dimension.value-not-found` (`lines[0].dimensions[1]`).
  `[LINE=MAIN, LINE=SIDE]` → `dimension.set-duplicate-dimension`.
- **DC13 — The account's value postings.** Given DC1, then account 3000 gets `[{ LINE, code-mandatory }]`. When
  `{ e1, 1, [DEPT=SALES] }`. Then refused `dimension.value-posting-mandatory` (`lines[0].dimensions`).
- **DC14 — Persons only; an agent builds the payload.** An agent's DC1, executed or simulated, is refused
  `journal.person-only` before any other check (month-end G52): nothing is posted, no number is drawn, and no error
  about the lines comes back. The same agent reads `journal.dimension-line-list?documentNo=SI-1` and gives the person
  the link of DW12.
- **DC15 — No series.** Given a company whose pack has no series DC → `kernel.unknown-number-series`.
- **DC16 — Simulate.** Simulating DC1 returns DC-1's entry and events and writes nothing. No number is drawn, and e1
  line 1's current dimensions stay `[DEPT=SALES]`.
- **DC17 — Two at once.** Two corrections of e1 line 1 (to `[LINE=SIDE]` and to `[LINE=MAIN]`) decided at the same time.
  One commits. The other conflicts on `ledger.document-dimensions/{company}:SI-1` and reruns. Its line 0 copies the
  first one's new dimensions. Each entry sums to zero, and the line's current dimensions are the second one's.
- **DC18 — The lines of a document.** Given DC1. `journal.dimension-line-list?documentNo=SI-1` returns
  `e1:0` (1200, +1,240.00, no dimensions, not correctable: `party`), `e1:1` (3000, −1,000.00, `[DEPT=SALES, LINE=SIDE]`,
  `correctedBy` DC-1, correctable) and `e1:2` (2410, −240.00, not correctable: `control-account`). DC-1's own lines are
  listed under `documentNo=DC-1`, not correctable (`correction`).
- **DC19 — A credit memo after a correction takes the posted values, and warns (today's behaviour, pinned).** Given
  DC1. When `sales.post-credit-memo` credits SI-1 in full on 25 Nov (reason "Cancelled"). Then CM-1's 3000 line is
  +1,000.00 in `s(DEPT=SALES)`, e1 line 1's posted values, not its current `[DEPT=SALES, LINE=SIDE]`. The credit memo
  is accepted with the warning `dimension.source-corrected` (`invoiceNo`, args `documentNo` SI-1, `corrections` DC-1).
  November on 3000: LINE=SIDE −1,000.00 and no LINE +1,000.00 (the account's total is 0.00). The same credit memo of an
  invoice without a live correction (or after DX1) has no warning.
- **DC20 — The line list shows a document's credit memos.** Given DC19. `journal.dimension-line-list?documentNo=SI-1`
  returns DC18's three rows, then CM-1's: its 3000 line (+1,000.00, `[DEPT=SALES]`, correctable) and its 1200 and 2410
  lines (not correctable), each with `documentNo` CM-1. Correcting CM-1's 3000 line to `[DEPT=SALES, LINE=SIDE]` (DC-2)
  brings LINE=SIDE and no LINE in November back to 0.00.
- **DC21 — Reversals warn too.** Given DL6's GJ-1 and a correction of its 4100 line to `[DEPT=SALES]`. `journal.reverse`
  of GJ-1 on 3 Dec posts 4100 −50.00 with `[DEPT=ADMIN]`, as posted, with the warning `dimension.source-corrected`
  (`journalNo`, args GJ-1 and the correction's number). The reversal shares the number GJ-1, so the line list of GJ-1
  shows its lines with the journal's. `bank-entry.reverse-posting` of a bank posting with a corrected contra line warns
  the same way (`entryId`); so do `purchase.post-credit-memo` (`invoiceNo`) and `sales.reverse-credit-memo` and
  `purchase.reverse-credit-memo` of a corrected credit memo (`creditMemoNo`).
- **DC22 — Not before the source.** DC1 with `postingDate: 2026-11-05` → refused `journal.correction-before-source`
  (`postingDate`, args `date` 2026-11-10, `line` `lines[0]`).

### 7. Reversing a correction

- **DX1 — Reverse.** Given DC1. When `journal.reverse-dimension-correction { correctionNo: "DC-1" }` (reason). Then an
  entry DC-1 on 10 Nov, kind `ledger.dimension-correction` (kept by `JournalEntry.Reverse`): 3000 −1,000.00
  `s(DEPT=SALES)` and 3000 +1,000.00 `s(DEPT=SALES, LINE=SIDE)`, tax date 10 Nov. Events:
  `ledger.dimension-correction-reversed { no: "DC-1", postingDate: null }` and `ledger.line-dimensions-changed { e1, 1,
  "DC-1", from: s(DEPT=SALES, LINE=SIDE), to: s(DEPT=SALES), reversal: true }`. LINE=SIDE in November is 0.00 again. e1
  line 1 can be corrected again from `[DEPT=SALES]`.
- **DX2 — Dates.** DX1 with `postingDate: 2026-12-01` → the negation posts on 1 Dec. A date before the correction →
  `journal.reverse-before-posting` (`postingDate`). Given November closed: with no date the negation posts on 1 Dec
  2026, the first open date, and November's analysis keeps DC-1; with `postingDate: 2026-11-10` → `period.closed`
  (`postingDate`).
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
  DP1's numbers. `report.define` accepts a row or column filter `LINE:SIDE` (R13 and R28 amended), and a saved
  definition whose dimension stops being global still runs (reporting decision 16 amended).
- **DP3 — Two filters.** `dimension=DEPT:SALES&dimension=LINE:SIDE` → SI-1 only.
- **DP4 — Corrections count.** Given SI-1 posted with `[DEPT=SALES]` and corrected by DC1. The IS for November with
  `dimension=LINE:SIDE` shows revenue 1,000.00. G/L detail with that filter lists DC-1 line 1 (−1,000.00) only. Without
  the filter, account 3000 lists e1 line 1, DC-1 lines 0 and 1, and the lines of SI-2 and SI-3. Their sum is
  −1,700.00, as before DC1.
- **DP5 — Columns by dimension.** `GET /reports/run/IS?from=2026-11-01&to=2026-11-30&columnsBy=LINE`. The IS's amount
  column (code C) becomes `C:MAIN` "… · MAIN", `C:SIDE`, `C:~` "… · No LINE" and `C`, each split column with `split:
  { column: "C", dimension: "LINE", value }` (`value` null for `C:~`). The revenue row reads 200.00, 1,000.00, 500.00
  and 1,700.00, and every formula row computes in each of the four columns. A value with only zero cells has no column,
  and `C:~` appears only when it has a non-zero cell. `run_report` takes `columnsBy` the same way.
- **DP6 — Unknown dimension.** `columnsBy=REGION` → `report.dimension-not-found` (`columnsBy`).
- **DP7 — Lines carry their values.** G/L detail lines have `dimensions` (the set's values sorted by code).
  `account.journal-line-list` rows have `sequence`, `line` and `dimensions`.
- **DP8 — The projection by set.** After the key change, `account_period_balance` has one row per account, month,
  slots, set id and closing mark, unique on (company, account, period, slots, set id, closing). Rebuilding it from
  `journal_line` gives the same rows as the incremental projection, in both kernels.
- **DP9 — Year-end close carries the set id.** Given SI-1 (slot 1 SALES, `s(DEPT=SALES, LINE=SIDE)`), SI-2 (slot 1
  SALES, `s(DEPT=SALES)`) and SI-3 (no slot, `s(LINE=MAIN)`) as the only income and expense of 2026; the ledger setup's
  `yearEndResultAccount` 2950 (an equity account); fiscal year 2026 with January–November closed after the postings
  and December open; and every other step of the close done (`year-end-close.md`, its givens). When `year-end.close`
  for 2026. Then the closing entry `YE2026-12` on 31 Dec has its lines ordered by account, then slots 1–4 (null first,
  then ordinal), then set id ascending (year-end-close.md's order with the set id added): 3000 +200.00 (no slots,
  `s(LINE=MAIN)`); then the two lines with slot 1 SALES, 3000 +500.00 (`s(DEPT=SALES)`) and 3000 +1,000.00
  (`s(DEPT=SALES, LINE=SIDE)`), the one with the smaller set id first; then 2950 −1,700.00 with no dimensions.
  `year-end.closed` has result 1,700.00 and accounts 1 (it counts accounts, not lines). The slots are copied verbatim
  as in YE15a. The IS for 2026 with closing entries included is 0.00 for every LINE value and for "No LINE".
- **DP10 — The read cost is bounded by the sets.** Given account 3000 with one line in each of 40 sets in every month
  of 2026–2035 (4,800 lines), 8 of the sets holding LINE=SIDE. When the balance of 3000 at 31 Dec 2035 is read, and
  the IS for 2035 with `dimension=LINE:SIDE`. Then the balance reads 4,800 projection rows (120 months × 40 sets) and
  no journal line of a whole month, counted with `CountingKernelHistory` as in BP15–BP16. The filtered IS returns the
  sum of the 8 sets' lines from at most 12 × 40 rows of 3000. Both equal a sum over `journal_line`.
- **DP11 — Concurrent writers with sets (BP41 with sets).** 8 writers × 15 commands each post a March and an April
  entry on 1000 with lines in `s()`, `s(DEPT=SALES)` and `s(DEPT=SALES, LINE=SIDE)` (two of them with the same slots),
  against 3000; half list April first and the lines in the other order. All 120 commit with exact totals per key and
  set, and `pg_stat_database.deadlocks` does not move.
- **DP12 — An empty filter matches nothing.** `dimension=LINE:SIDE&dimension=LINE:MAIN` (no set holds both) and
  `dimension=DEPT:ADMIN&dimension=LINE:SIDE` (never used together) show 0.00 in every cell and no G/L line.
  `dimension=LINE:SIDE` in a company where no line used SIDE shows 0.00, never the unfiltered totals.
  `JournalLineQuery` and `PeriodBalanceQuery` with `DimensionSets = []` return nothing; with null, everything.
- **DP13 — The migration.** Given a database at kernel schema 20 with lines in three sets, a closing entry and a
  parallel-ledger line (BP32's data, with dimensions). When the kernel migrates to schema 21. Then
  `account_period_balance` equals the `GROUP BY` of the primary-ledger lines by (company, account, month, slots, set
  id, closing), and `journal_line` is unchanged. Setting the version number back to 7 (migrations 8 to 21 run again)
  and migrating again gives the same rows; so does setting it back to 14, where migration 15 meets rows that differ
  only by set id and empties the projection first (decision 22). A database with no non-zero set id migrates without
  a refill.
- **DP14 — Split columns: formulas, checks and explain.** Given a definition `LINES` with rows `REV` (3000, flip) and
  a formula row `TOT = REV`, the amount columns `NOV` (net, November) and `OCT` (net, October), a formula column
  `DIFF = NOV - OCT` and a balance check `REV - TOT`. When it runs with `columnsBy=LINE`. Then the columns are, in
  order, `NOV:MAIN`, `NOV:SIDE`, `NOV:~`, `NOV`, `OCT:MAIN`, `OCT:SIDE`, `OCT:~`, `OCT`, `DIFF:MAIN`, `DIFF:SIDE`,
  `DIFF:~`, `DIFF`: one value list for every column. `DIFF:SIDE` = `NOV:SIDE` − `OCT:SIDE` = 1,000.00. `TOT` equals
  `REV` in every column. `checks.unbalancedColumns` can name only `NOV`, `OCT` and `DIFF`. Explaining `NOV:SIDE`
  (1,000.00) lists SI-1's 3000 line, and its query has `LINE:SIDE` among its dimensions. Explaining `NOV:~` (500.00)
  lists SI-2's line only, and its query has `withoutDimension: "LINE"`.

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
  order forms. A top-level list (a project's dimensions) uses it instead of the plain grid. An invoice prefilled from a
  shipment or receipt shows the order line's values in it (DL21).
- **DW4 — Simulate shows the filled values.** The simulated entry shows each line's dimensions as text, so the values
  the server filled are seen before *Post*. An error on `lines[i].dimensions` (VP2) is shown on that cell.
- **DW5 — Dimensions page.** *Setup → Dimensions* / *Seadistus → Dimensioonid* lists `dimension.list` (Code, Name,
  Global / Globaalne) with *New dimension*. The record has DR2's lists and action.
- **DW6 — Global dimensions panel.** It shows four slot pickers filled from the rows' global slots. Setting slot 2 to
  LINE and saving asks the reason, simulates, and sends `dimension.set-global { global2: "LINE" }` only. Clearing slot 1
  sends `{ global1: null }`. A refusal (GS3) is shown on the slot.
- **DW7 — Default dimensions on records.** Customer A's record shows *Default dimensions* / *Vaikedimensioonid* as a
  grid (Dimension, Value, Value posting / Väärtuse reegel). The action opens the `dimension.set-defaults` form
  prefilled, with a *Reason* / *Põhjus* field whose hint says when it is required. Removing a row and saving sends the
  remaining list with `expectedVersion`. A refusal `dimension.value-posting-reason-required` is shown on the reason. The
  same holds on the vendor, item and account records. Value posting options: *None / Puudub*, *Code mandatory / Kood
  kohustuslik*, *Same code / Sama kood*, *No code / Koodita*.
- **DW8 — Correct dimensions from a document.** SI-1's record offers *Correct dimensions* / *Paranda dimensioone*. The
  screen lists DC18's rows, and after a credit memo DC20's. The rows of 1200 and 2410 are greyed with *Party line* /
  *Osapoole rida* and *Control account* / *Kontrollkonto*. *Set for all lines* / *Määra kõigile ridadele* with LINE =
  SIDE puts LINE=SIDE into the 3000 row's new set, replacing any LINE value. Posting date (empty: *Original dates, or
  the first open date* / *Algsed kuupäevad või esimene avatud kuupäev*) and reason, then *Simulate* shows DC-1's entry
  and *Post* posts it. Rows whose new set equals the current one are not sent; with no changed row, *Post* is disabled.
- **DW9 — From an account's lines.** Account 3000's journal lines (related list) show a *Dimensions* column. A row's menu
  has *Correct dimensions*, which opens the screen with that one line (`journal.dimension-line-list?sequence=e1&line=1`).
- **DW10 — The server decides who posts.** The action shows to every user. Without `ledger.post` the server refuses
  `auth.missing-scope`, and an agent's command is refused `journal.person-only` before any check (DC14); the screen
  shows the refusal and offers no agent path.
- **DW11 — Reports.** The reports page has *Dimension filter* / *Dimensiooni filter* (dimension, then value;
  repeatable), which writes `dimension=CODE:VALUE` to the address. *Columns by* / *Veerud dimensiooni järgi* writes
  `columnsBy=CODE`. The "No LINE" column header reads *No LINE* / *LINE puudub*. G/L detail shows a column per global
  dimension (header = code), with the value from the line's `dimensions`.
- **DW12 — An agent's link.** Opening `/corrections/dimensions?documentNo=SI-1&new=e1:1:DEPT=SALES,LINE=SIDE` lists
  DC18's rows with the 3000 row's new set prefilled as `[DEPT=SALES, LINE=SIDE]`. Nothing is sent until the person
  enters the reason, simulates and posts. A `new` naming a line that is not listed is shown as a notice and left out; a
  value that does not exist is shown on its row when simulating (`dimension.value-not-found`).

## Invariants (property-tested)

- **INV1 — Any dimension's analysis is exact (review minor 17).** For random histories (postings with random sets,
  corrections and their reversals, credit memos, global remaps, a year-end close), every report and G/L amount for
  every account, date range, closing mode and filter of up to two dimension values (through the set index and the
  projection, whole and partial months) equals a brute-force sum over `journal_line` of the lines whose set holds every
  filtered value. The `columnsBy` cells of a column (each value and "No D") add up to its total. A filter no set
  satisfies gives 0.00.
- **INV2 — A correction moves no balance.** After any sequence of postings, corrections and reversals of corrections,
  every account's balance per period, every party's balance and every ledger's sum equal those of the same postings
  without the corrections. Every correction entry sums to zero per account and per ledger.
- **INV3 — A correction moves exactly the analysis.** Correcting line L (account X, amount A, current set s₀) to set
  s₁, with the pair posted on date d (L's own date, the given date or the first open date), changes X's per-set totals
  on d by −A at s₀ and +A at s₁, and nothing on any other date, account or set. So the totals of a date range that
  holds d move, and those of a range that does not stay. Reversing it on d′ restores the per-set totals of every range
  that holds both d and d′.
- **INV4 — The ledger is immutable.** No correction or reversal updates or deletes a `journal_line` or `journal_entry`
  row. A correction of n lines adds exactly 2n lines.
- **INV5 — Current dimensions.** A line's current dimensions are the `To` of its last correction that is not reversed,
  else its posted dimensions. The first line of every correction pair equals them verbatim (slots and set id).
- **INV6 — The built-in rule.** For any request the built-in keeps every value of the line (the payload's and the
  order line's), has each dimension at most once, never fills a dimension a *no code* default blocks, fills *same code*
  values before others, and is deterministic. The value-posting checks pass exactly when the result satisfies every
  default of every source.
- **INV7 — Replay.** Replaying events rebuilds identical defaults, document-dimension states, correction states and
  the set index. Rebuilding the balance projection equals the incremental one.
- **INV8 — Remapping changes no number.** Every report amount filtered or split by any dimension is the same before and
  after any `dimension.set-global`.
- **INV9 — Gapless.** DC numbers are gapless and unique under concurrency and retries (the kernel's numbering).
- **INV10 — The set index is the registered sets (review M7).** For every registered set and each of its values
  (D, v) the index has exactly one entry (partition D, sort key v and the set id), and it has no other entry. Every
  non-zero `dimension_set_id` of a journal line is a registered set of its company. Building the index from the set
  streams (a first start, a rebuild) gives exactly the entries the commits wrote.
- **INV11 — SNI and GRNI clear per set.** For random orders, shipments, receipts, matched invoices (with and without
  payload values, with changing defaults) and their credit memos, the SNI balance of each set equals the not-invoiced
  value of the shipment lines posted with that set, and the same holds for GRNI and receipt lines.

## Simulate

Every new command is simulated through the commit path: `dimension.set-global` and `dimension.set-defaults` return
their events (the person-only and reason rules refuse a simulation as they refuse an execution); the families of
decision 7 return their entries with the resolved dimensions (defaults, the order line's values and the rule
included); a correction and its reversal return their entries, events and number, and an agent's simulation of either
is refused like its execution (G52). The six compensating commands return the warning `dimension.source-corrected` in
their simulation too. Simulate writes nothing, draws no number and writes no list index entry. Reads (lists, reports)
have nothing to simulate.

## Replaceable rules (#549)

- **Slot `finance.line-dimensions`**, a decision rule (`DecisionRule`, title *Line dimensions* / *Rea dimensioonid*,
  description "Which dimension values a posting line gets from its own values and the default dimensions of its party,
  item and account"). It is bound per company with `rule-binding.set`, which is person-only (setup.admin).
- **Request** `finance.line-dimensions-request`: the company, the command's contract name, the line's own values (the
  payload's, and for a matched line the order line's) and every subject of the line in priority order with its
  defaults. It carries no names and no amounts.
- **Built-in** (decisions 5 and 6): keep the line's values. Block the dimensions any *no code* default names. Then fill
  *same code* defaults, then the other defaults that have a value, each in source order, skipping dimensions already
  present or blocked. Sort by dimension code.
- **Check**: the result keeps every value of the line, names each dimension at most once, and has non-empty codes.
  Otherwise `kernel.rule-result-invalid`.
- **External path**: explicit values on the line (the payload's, or the order line's on a matched line). They always
  win, and a provider cannot drop them. A correction takes explicit values only.
- **Not replaceable**: the value postings (decision 9; validators after any provider) and the slot columns (the
  kernel's, from today's global setup). `finance.document-corrections` and `finance.document-credits` are module slots,
  not company rules.
- **No marker on events**, as numbering decision 20: the audit record holds the binding version in its read set.
  Adding a marker to some twenty event types would add little.

## Amends

- `docs/specs/slice-4/reporting.md` decision 9 ("Dimension filters are global dimensions only"): any dimension, through
  sets. Decision 16: a saved definition whose dimension stops being global still runs. R13 and R28: a non-global
  dimension (`PROJ=P1`) is accepted, and `report.dimension-not-global` is no longer raised. The tests
  `StatementTests.cs` 305 and `DefinitionTests.cs` 325–327 change with them.
- `docs/specs/year-end-close.md` decision 3: closing lines keep the slot values verbatim **and** carry the set id, one
  per (account, slots, set id). YE15: E7's PROJ P1 puts its 3000 line in its own set, so the close has a line for it.
  YE87: the rows carry the set id. YE90 and YEE2: the `LedgerBalanceRead` audit value's rows carry the set id, so its
  hash changes. The closing lines' order (account, then slots 1–4) gains the set id as its last key (DP9). YE
  scenarios that expect set id 0 on closing lines change with it.
- `docs/specs/balance-projection.md` open question 3, ADR 0029 (items 1 and 7 and the consequences) and ADR 0040's key:
  the key includes `dimension_set_id`, the design doc's grain; the slot columns stay. **ADR 0060 amends ADR 0029**
  (decisions 19 and 22). BP1 and BP10 list rows with the set id; BP32 migrates to schema 21; BP40 and BP41 also run with
  several sets per key (DP11). Migration 15 gains the guard for a re-run over rows at the set grain (decision 22,
  DP13).
- `docs/specs/orders.md`: the prefill reads give the order line's values; matched invoice lines take them as their own
  (decision 7a); `ShipmentMatch` and `ReceiptMatch` gain `Values` and `ItemNo`.
- `docs/specs/slice-2/crm.md` decision 14 and R28a–R28d (quote lines are checked when built and again at issue): the
  checks include the dimension rule and the value postings (decision 8a).
- `docs/specs/slice-4/reports-and-navigation-ui.md` RN19 ("Not in this change": the dimension picker): now in this spec
  (DW11).
- `docs/specs/general-journal-ui.md` and `docs/specs/bank-web.md`: their line grids gain the dimension set editor (DW3).
- `web/src/api/realContracts.test.ts` 83 ("lines have … and no dimensions"): `sales.post-invoice` lines gain
  `dimensions` with the dimension-set widget (DR4, DW1), and the test changes with it.
- Audit read sets: the commands of decision 7 and the quote commands also read the defaults streams of their subjects
  and the rule binding, so a test that pins such a command's complete read set changes with it (DL5 is about events
  and entries).
- The design doc is unchanged: its decisions (four global columns plus a set, mandatory dimensions as validators, the
  projection's grain, closed periods corrected in the first open one) are what this spec builds.

## Not in this change

- Defaults on the records of stock documents, projects, contracts, manufacturing and quotes (their lines keep their
  own values; the invoices they post get defaults like any invoice), on shipments and receipts (they take the order
  line's values), and on payments. Lines matched to return receipts or return shipments keep today's behaviour.
- Header dimensions on documents. Dimensions on receivables, payables, tax, bank and inventory lines.
- Default priorities set per company or per command (replace the rule instead). Dimension combinations (blocked
  pairs). Renaming or blocking dimensions and values.
- Correcting a line with a party, stock or cost object, on a control account, or of a closing entry. "Correct every line
  matching a filter" as one action: an agent or the web builds the list.
- Compensating commands taking a corrected line's current dimensions: #847. Agents posting corrections:
  not now (Q1).
- Showing the defaults in the line editor before *Simulate*. A "no value" report filter (only the "No X" column of
  `columnsBy`). Customer and vendor statements, aging and budgets per dimension.

## Known limits

1. A line cannot drop a default without giving another value (decision 5). Workaround: post it, then correct it.
2. A correction checks the account's value postings only. The party and item of the source line are not on it.
3. Value postings on an account whose lines carry no dimensions by design have no effect (VP8). The hint of the value
   posting field says where they are checked: lines of document revenue and expense, journal lines, bank contra lines
   and order lines.
4. Nothing posted before this change is filled with defaults. **Closing entries posted before I14 carry set id 0**
   (year-end decision 3 as it was). After I14 every dimension filter, global ones included, goes through sets, so their
   lines match no value filter (review minor 10). An amount that includes the closing entries of such a year,
   filtered or split by any dimension, shows that year's income and expense per value as if it were not closed, and
   the closing amounts under "No {CODE}". Unfiltered totals stay right. Reopening the year and closing it again
   (`year-end.reopen`, `year-end.close`) posts closing lines per set; a hard-closed year keeps the limit.
5. **A compensating command takes the source line's posted dimensions** (decision 18a): a credit memo of a corrected
   invoice line, the reversal of a corrected credit memo, `journal.reverse` and `bank-entry.reverse-posting`. The
   analysis is off by the corrected amount until that document's line is corrected too. Each of them warns, and the
   correction screen lists credit memos and reversals with their source (DC19–DC21). Follow-up #847.
6. A correction cannot target an entry posted by an earlier step of the same plan: the entry has no sequence until it
   commits.
7. Recurring journal templates get no defaults and no value-posting checks when they are saved
   (`journal.create-recurring`, `journal.update-recurring`); both apply when `journal.post-recurring` posts them, and a
   breach refuses that run (VP12; review minor 14).
8. A correction adds a debit and a credit line to its account, so the account's debit and credit turnover (a trial
   balance's debit and credit columns, the `Debit` and `Credit` measures) grow by the corrected amount, though its net
   does not change (review minor 12).
9. A correction moves a whole journal line, not a document line (decision 10). Two invoice lines with the same account
   and values are one journal line and move together, and the document keeps its posted values.
10. A balance reads one projection row per month and set used on the account (decision 22). An account posted with
    thousands of different sets reads that many rows per month; a yearly roll-up is the follow-up if a company needs
    one.

## Increments

Each takes one to three hours, except I14 (the review asked for the projection key and the year-end close in one
increment: either alone breaks the other's scenarios). Each ends with its scenarios green, fast CI, the `code-reviewer`
round, and the system documentation of the components it touches (`docs/system/components/…`; `reference/`
regenerated).

| # | Increment | Scenarios | Hours | After |
|---|---|---|---|---|
| I1 | #411: `dimension.set-global` with optional slots; the contract test across OpenAPI, MCP, UI metadata and the reader | GS1–GS8 | 1–2 | — |
| I2 | Dimension reads: `dimension.list`, record `dimension`, `dimension.value-list`, lookups `dimension` and `dimension-value`; references and lookup filter on `DimensionValueRef` and the global slots; `widget: "dimension-set"` in UI metadata | DR1–DR5 | 2–3 | — |
| I3 | `dimension.set-defaults` (event, state, checks, account subjects, the person-only and reason rules of control changes), `dimension.default-list` with its index | DF1–DF5, DF6 (account), DF7–DF11, DF13–DF15 | 2–3 | — |
| I4 | Subject validators (Sales, Purchasing, Inventory); `defaultDimensions` and the action on the account, customer, vendor and item records | DF6 (customer, vendor, item), DF12 | 2 | I3 |
| I5 | Slot `finance.line-dimensions` (built-in, check, `DecisionRule`) and `LineDimensions.Resolve` with its error fields; used by `journal.post`, `journal.post-recurring`, `bank-entry.post-to-account` | DL5–DL8, DL14, DL16–DL18, DL19 (DL6) | 3 | I3 |
| I6 | Sales and purchase invoices and standalone credit memos use `LineDimensions`, whoever built them (`SalesLineChecks`, so quotes are checked too) | DL1–DL4, DL9–DL11, DL19 (DL1), DL24, DL25 | 2–3 | I5 |
| I7 | Order lines use `LineDimensions` (party and item); matched lines carry the order line's values (the two prefill reads; `sales.shipment-match` and `purchase.receipt-match` answer values and item) | DL12, DL13, DL15, DL20–DL23 | 3 | I6 |
| I8 | Value-posting checks in `LineDimensions.Resolve` | VP1–VP12 | 2–3 | I5, I6 (VP3, VP5, VP6, VP8–VP11), I7 (VP7) |
| I9 | Kernel: `IReadContext.PostedEntryAt(sequence)` returning `PostedEntry`, company-filtered, in both kernels; ADR 0060 (the read) | (DC9 at kernel level) | 1–2 | — |
| I10 | `journal.correct-dimensions`: rules, dates (first open date, not before the source), events, the document stream, series `DC` (ledger constant and the Estonian pack's next version) | DC1–DC17, DC22 | 3 | I9 |
| I11 | `journal.dimension-line-list`: reasons, current values, `correctedBy`, and credit memos through `finance.document-credits` (Sales and Purchasing add theirs) | DC18, DC20 | 2 | I10 |
| I12 | `journal.reverse-dimension-correction`; explain facts on correction lines ("corrects SI-1 line 1") | DX1–DX4 | 1–2 | I10 |
| I13 | Compensating commands warn: `finance.document-corrections` (Ledger provides) and `dimension.source-corrected` in the six commands | DC19, DC21 | 2 | I10 |
| I14 | Kernel and year-end together: projection key with `dimension_set_id` (migration 21, lock order, set-filter index), `DimensionSets` on `JournalLineQuery` and `PeriodBalanceQuery` (empty matches nothing), `PeriodBalance.DimensionSetId`, `LedgerBalances` per set, closing lines with the set id; both kernels; ADR 0060 (the key, amending ADR 0029) | DP8–DP11, DP13 | 4–5 | — |
| I15 | Finance set index (list index); report and G/L filters through sets for any dimension (amends reporting decisions 9 and 16, R13, R28); dimensions on G/L detail lines and account journal lines | DP1–DP4, DP7, DP12 | 3 | I14 |
| I16 | `columnsBy` on `GET /reports/run/{code}` and `run_report`: codes, formula rows and columns, checks on totals, explain of split and "No" cells | DP5, DP6, DP14 | 2–3 | I15 |
| I17 | Web: dimension set editor (`widget: "dimension-set"`, row-scoped lookup filter) in every line grid and for top-level lists; simulate preview | DW1–DW4 | 3 | I2 |
| I18 | Web: dimensions page, global dimensions panel, default dimensions on records | DW5–DW7 | 2–3 | I2, I4 |
| I19 | Web: the correction screen from documents, account lines and an agent's address | DW8–DW10, DW12 | 3 | I11, I17 |
| I20 | Web: reports dimension picker, *Columns by*, G/L dimension columns | DW11 | 2–3 | I15, I16 |

I1–I8 make defaults usable by API and MCP. I9–I13 make corrections usable. I14–I16 can wait without touching anything
before them, and I14 lands whole. The web increments follow their server parts.

## Questions for Villem

1. **Should agents later propose dimension corrections through the review queue?** As decided here (decision 15),
   corrections are person-only like general journals: an agent's command and even its simulation are refused
   (month-end G52). So an agent finds the lines and hands a person a prefilled correction screen, and the person
   simulates and posts. A correction moves no balance, only the management analysis by department or business line.
   The agent-first alternative is to let agents submit corrections and have the policy engine route them to approval
   (*approval required*), so a person approves a simulated proposal in the queue. **Recommendation:** keep person-only
   until corrections have been in use for a few months, then decide. The change would be decision 15 and a policy;
   nothing else in this spec depends on it.

   **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
   correcting dimensions stays person-only. Agents can already prepare the correction. Widen it after some months of
   use.
