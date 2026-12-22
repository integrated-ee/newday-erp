# Fixed assets and depreciation (#142)

**Goal.** A company keeps a register of its fixed assets (machines, buildings, land, software) and lets the system do
the routine work: record what an asset cost, depreciate every asset every month, take it off the books when it is sold
or scrapped, and write it down when it lost value. The register and the general ledger agree by construction: the
asset accounts take no journals, and every line on them names its asset. Every posting is simulated first and has a
compensating command. The month's depreciation is a close step: a month cannot be closed while depreciation is due in
it. An agent (or a schedule) posts the monthly run; people decide write-downs and changes of estimates. Estonian
specifics (the classes and accounts of the chart, VAT return box 5.2) come from `Localization.EE`.

**Status.** Draft by the spec author (agent), 22 Dec 2026, for #142. Not yet reviewed. The author decided everything
below under Villem's delegation of 5 Nov (the orchestrator logs them on #194), except the two *Questions for
Villem* at the end.

**Issues.** #142 (workstream Supply chain, milestone R2 Reseller; scope: depreciation books and methods, scheduled
depreciation). Depends on #138 (release 2 module designs). Builds on:
- `docs/specs/inventory.md` — protected accounts through `account.uses`, the unreferenced-balance warning and the
  opening receipt; this spec copies all three for asset accounts;
- `docs/specs/slice-4/period-close.md` — close blockers (`PeriodSlots.CloseBlockers`; decided questions 2 and 7);
- `docs/specs/year-end-close.md` — "depreciation (no fixed assets yet) will add their own blockers through the same
  slot" (decision 19);
- `docs/adr/0041-replaceable-decision-rules.md` and `docs/specs/rule-bindings.md` — decision rules;
- `docs/adr/0039-explain-by-cost-object.md` — journal lines carry a cost object; explain totals by it;
- `docs/adr/0044-journal-entry-kind.md` — entry kinds;
- `docs/specs/standalone-credit-memos.md`, `docs/specs/slice-2/purchases.md` — purchase invoices and credit memos;
- `docs/specs/slice-3/tax-returns.md` — return line rules;
- `docs/specs/auto-pack-updates.md` — Additive and Modifying (held) pack steps;
- `docs/specs/demo-data.md` — the demo companies depreciate with a recurring journal until this module exists (line 675).

**Design doc.** *Architecture*, release 2 "Reseller": "… costing, fixed assets, scanner app …". *Accountant, close
workbench*: "Each close step is a command with a preview: cost adjustment, revaluation, depreciation, accruals,
soft-close. Blockers are shown explicitly." *Scheduled jobs*: "MRP runs, reminders, depreciation, report packs and
exchange-rate imports use it". *Documents, reporting, migration*: "Control accounts reject direct postings. Their
balances come only from open items, so subledgers equal the G/L by construction." The design doc has no other
fixed-asset passage. Nothing here changes a design doc decision.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, rows,
journal lines (debit positive) or a typed error (`code`, field). Amounts in EUR. A journal line's cost object is shown
as `[FA-0001]` (ADR 0039, kind `fixed-asset`), its dimensions as `{DEPT OPS}`. Every command scenario is also
simulated: the simulation returns exactly what execute writes, including the number preview, and writes nothing
(design rule 3).

## Increments

Each increment is one to three hours of agent work and one pull request, except I10 and I11, which merge together
(I10 alone breaks the demo scenarios: see I11).

| Increment | Projects | Scenarios | What it delivers | Depends on |
| --- | --- | --- | --- | --- |
| **I1. Module, classes, protected accounts** | new `NewDay.Modules.FixedAssets`, Kernel.Abstractions (`CostObjectKinds.FixedAsset`), Host (scopes, permission set) | FA1–FA15 | The module and its registration; `fixed-asset-class.set` and the class record; the `account.uses` provider; the unreferenced-balance warning; scopes `fixed-assets.setup` and `fixed-assets.post`; the component page `docs/system/components/Modules.FixedAssets.md`; an ADR summing up decisions 1–5 | — |
| **I2. Assets** | FixedAssets | FA20–FA32 | `fixed-asset.create` and `fixed-asset.update`, the asset record, numbering (`FA`), the decision rule `fixed-assets.depreciation-start`, the list and lookup | I1 |
| **I3. Acquisitions** | FixedAssets | FA40–FA54 | `fixed-asset.acquire` (ordinary, with brought-forward depreciation, opening), the asset ledger stream and movement rows, the posting document (`FP`), `fixed-asset.reverse-posting` for acquisitions, explain | I2 |
| **I4. The depreciation rule and the schedule** | FixedAssets | FA60–FA70 | The decision rule `fixed-assets.depreciation` (straight line, declining balance, none) with its check; the projected schedule read | I3 |
| **I5. Depreciation runs** | FixedAssets | FA80–FA99 | `depreciation.post` (classes filter, explicit amounts), `depreciation.reverse`, the scheduled input, the run document (`DEP`) | I4 |
| **I6. Close** | FixedAssets | FA100–FA105 | The hard close blocker `depreciation.not-posted` (period close and year-end close) | I5 |
| **I7. Disposals** | FixedAssets | FA110–FA121 | `fixed-asset.dispose` with catch-up depreciation and gain or loss; its reversal | I5 |
| **I8. Write-downs and changes of estimates** | FixedAssets | FA130–FA143 | `fixed-asset.write-down`, `fixed-asset.write-back`, `fixed-asset.change-terms`; their reversals | I5 |
| **I9. Assets on purchase invoices** | Purchasing, TaxReturns, FixedAssets | FA150–FA160 | `fixedAsset` on purchase lines, the slot `purchase.asset-line`, the contributor (acquisitions and credits), credit memos and their reversals, the capital-goods mark on purchase tax lines and return line rules | I5 |
| **I10. Estonia** | Localization.EE, TaxReturns tests | FAE1–FAE9 | Pack version 23: accounts, protected 1700/1790 (held for existing companies), five classes, series `FA`, `FP`, `DEP`; KMD box 5.2 | I9 |
| **I11. Demo data on the module** | tools/NewDay.DemoData | FAD1–FAD3 | The demo companies register their assets and run depreciation instead of the `DEPR` journal | I10 (same PR) |
| **I12. Reads and web** | FixedAssets, web | FA180–FA190, FAW1–FAW8 | Register, movements (roll-forward) and reconciliation reads; navigation; the asset record; the run, disposal and class forms; Estonian labels | I8, I9 |
| **I13. Memo books** (deferred, Q2) | FixedAssets | FA170–FA176 | `depreciation-book.set`, terms per book, runs and write-downs per book without postings | I12 |

Every increment updates `docs/system/components/Modules.FixedAssets.md` (and the pages of the other components it
touches) and regenerates `docs/system/reference/`. The generated contracts (REST, MCP tools, UI metadata, schemas)
come from the records below (design rule 5); nothing is hand-written twice. Every command and read is reachable over
REST and MCP the same way as in the web app (#578).

## What exists today

There is no fixed-asset code in `src/`. The pieces this spec builds on:

- **Ledger.** `revaluation.post` (`src/NewDay.Modules.Ledger/Revaluation.cs`, `Revaluations.cs`) is the model for a
  period-end run: numbered (`RV`), agents allowed, simulated as its preview, refused when there is nothing to do
  (`revaluation.nothing-to-revalue`), reversed with a reason on its own date (`Revaluations.cs` 127–131), and reported
  as a hard close blocker (`LedgerCloseBlockers.cs`). Recurring journals run from schedules through an
  `IScheduledInput` that fills the posting date (`RecurringJournalInput.cs`). Today companies depreciate with a
  recurring journal on the asset accounts.
- **Kernel.** `JournalLine` carries an optional `CostObjectRef CostObject`; `CostObjectKinds` knows
  `production-order` only (`src/NewDay.Kernel.Abstractions/Posting.cs` 134–161). Explain filters and totals an
  account by cost object and reports the unreferenced part (`Explain.cs` 108–128, ADR 0039). Entries carry a kind
  that `Reverse` keeps (ADR 0044). Period close asks the chained slot `period.close-blockers`
  (`PeriodClose.cs` 29–39). Schedules prepare commands through `IScheduledInput`; `ScheduledInputResult.Nothing(error)`
  skips an occurrence (`Schedules.cs` 448–501). Decision rules are chained slots with a built-in initial value and a
  check, bound per company with `rule-binding.set` (ADR 0041).
- **Finance.** `account.uses` (`src/NewDay.Modules.Finance/AccountUses.cs`): modules list the accounts they own and
  whether they allow direct posting; Finance refuses to turn direct posting back on, and every module refuses another
  module's account, with `account.in-use`. Number series and the `numbering.series` rule. Setup packs
  (`SetupPacks.cs`).
- **Inventory.** Protected inventory accounts (`src/NewDay.Modules.Inventory/PostingSetupHandlers.cs`): the account
  must not allow direct posting (`inventory.account-allows-direct-posting`), is locked once used, and the legacy
  balance shows as `inventory.unreferenced-balance`; the opening receipt converts it (inventory.md, INV19).
- **Purchasing.** `PurchaseLine` (`src/NewDay.Modules.Purchasing/PurchaseDocuments.cs` 21) has an account or a
  receipt match; the handler groups expense lines by account and dimensions and tax lines by category, rate and tax
  date (`PurchaseInvoiceHandlers.cs` 749, 792). The chained slot `purchase.receipt-match` (`PurchasingSlots.cs`) lets
  Orders answer without Purchasing referencing Orders, and Orders contributes its own events to purchase commands
  (`src/NewDay.Modules.Orders/ReceiptMatching.cs`, `InvoiceContributor`).
- **Tax returns.** A box sums tax lines matching `TaxReturnLineRule(direction, measure, treatments, categories, rate,
  party treatments)` (`src/NewDay.Modules.TaxReturns/TaxReturnDefinitions.cs` 40–47; lines from
  `TaxReturnModel.cs` 120).
- **Estonia.** The chart has 1700 *Materiaalne põhivara*, 1790 *Materiaalse põhivara akumuleeritud kulum* (both
  direct posting), 4300 *Põhivara kulum*, 3100 *Muud äritulud*, 4100 *Mitmesugused tegevuskulud*
  (`src/NewDay.Localization.EE/EstonianSetup.cs` 317–349; pack version 22, line 292). KMD box 5.2 *Põhivara
  soetamiselt tasutud või tasumisele kuuluv käibemaks* is always empty (`EstonianVatReturn.cs` 138; XML
  `fixedAssetsVat`, 236). The annual report maps 1700..1799 to `PPE`, 1800..1899 to `INTANGIBLES` and 4300..4399 to
  `DEPRECIATION`; a contra account reduces its asset line (annual-report.md decision 6, EE table).
- **Demo data.** The trading and projects companies post assets at cost and accumulated depreciation in their opening
  journal and depreciate with the recurring journal `DEPR` (`tools/NewDay.DemoData/Scenario/TradingCompany.cs`
  106–111, `ProjectsCompany.cs` 85–94, `ProjectsCompany.StandardDay.cs` 379–405).
- **Host.** Scopes in `src/NewDay.Host/Identity/ScopeCatalog.cs`; the seeded permission set *Bookkeeping*
  (`IdentityStartup.cs` 286–291).

## Decisions

1. **A module of its own, `NewDay.Modules.FixedAssets`** (name `fixed-assets`), depending on Finance and, from I9, on
   Purchasing. Purchasing never references it: purchase lines reach it through a slot and a contributor, as receipt
   matching reaches Orders. Why: the module boundary Orders already uses; a company without the module has no asset
   lines and Purchasing says so (`purchase.asset-lines-unavailable`).
2. **The cost model only.** An asset is carried at cost less accumulated depreciation and write-downs (RTJ 5 p21;
   IAS 16.30). The revaluation model is not built: Estonian GAAP does not allow it (RTJ 5 p83); a company that
   reports under full IFRS and wants it is a later increment.
3. **The register is the journal, by cost object.** A class names a cost account and an accumulated depreciation
   account. Both must not allow direct posting, are listed in `account.uses` (uses `fixed-asset-cost` and
   `fixed-asset-depreciation`, owner `fixed-assets`, no direct posting) and are locked once a posting used them.
   Every line the module posts on them names its asset as cost object `fixed-asset:{no}`. So per asset the G/L equals
   the register by construction (invariant FA203), and the reconciliation is a read, not a job. A balance posted on
   those accounts before they were protected shows as the warning `fixed-asset-class.unreferenced-balance`, and an
   opening acquisition converts it (as inventory's INV19). Why: the design doc's control-account rule, and the
   inventory precedent.
4. **Months are the unit.** Depreciation is computed per asset and month. A run (`depreciation.post`) is dated the
   last day of a month and posts every month that is due through it, including months it missed (catch-up), in one
   entry dated that day. Each asset keeps the last month it was depreciated through, so no month is depreciated twice,
   however runs are cut. Why: the design doc schedules monthly depreciation, and the close is monthly. The start is
   always the first day of a month (decision 7).
5. **Straight line is "remaining over remaining".** A month's amount is (book value − residual value) ÷ months left
   of the useful life, rounded half away from zero to the currency's precision; the last month takes the rest. With no
   change it gives the even amount (3,600.00 over 36 months is 100.00 a month). Every change — an addition, a purchase
   credit, a write-down, a new life or residual value — is spread over the remaining months without restating the
   past, which is exactly how RTJ 5 p30 (example 4) and IAS 16.51 treat a change of estimate and how IAS 36.63 treats
   depreciation after an impairment. One formula, no special cases.
6. **Declining balance** is book value × annual rate ÷ 12, but never less than the straight-line amount for the
   remaining months (the usual switch), and never below residual value; it needs a useful life as well as a rate, so it
   ends at residual value (FA62). RTJ 5 p25 names it next to straight line and units of production; units of production
   needs usage data and is left to a bound rule (*Not in this spec*).
7. **The start of depreciation is a decision rule.** RTJ 5 p29 and IAS 16.55: depreciation starts when the asset is
   available for use. The built-in rule starts on the in-service date if it is the first day of a month, else on the
   first day of the next month (full months of use). A company binds another rule (for example "the same month"); a
   person or agent can also give the start on the asset, and then the rule is not asked.
8. **Disposal depreciates the months that ended, then derecognises.** A disposal first posts the depreciation of
   every due month whose last day is on or before the disposal date, plus what the depreciation rule answers for the
   part of the disposal month (built-in: nothing; a company can bind a rule that prorates by days). It then removes cost
   and accumulated depreciation and books proceeds − book value as a gain or a loss (RTJ 5 p78; IAS 16.68, 16.71), all
   in one entry.
9. **Write-downs sit on the accumulated depreciation account.** A write-down credits the class's accumulated
   depreciation account and debits its write-down account (default: its depreciation expense account). The balance
   sheet shows cost and accumulated depreciation with impairment aggregated (IAS 16.73(d)); the register keeps the
   two apart. A write-back (reversal of a write-down) is capped at the asset's net write-downs; the further cap of
   RTJ 5 p71 (the book value had no write-down been made) is the person's judgment (known limits).
10. **Changes of estimates are prospective and explicit.** Before depreciation starts, `fixed-asset.update` changes
    the terms freely. After it, only `fixed-asset.change-terms` (person only, reason) changes method, life, rate or
    residual value, from a month that has not been depreciated (RTJ 5 p30; IAS 16.51, 16.61). The start never changes
    once depreciation began.
11. **Reversal undoes the latest posting first, on its own date.** Every posting command has a compensating command
    (design rule 4): `fixed-asset.reverse-posting` for acquisitions, disposals, write-downs and write-backs;
    `depreciation.reverse` for runs; a purchase credit memo or its reversal for asset lines of purchase documents. A
    reversal negates the original's entry on the original's date, so that period must be open, and it is refused while
    a later depreciation, disposal, write-down, write-back or change of terms touched the asset. A closed period is
    corrected forward (a write-down, a change of terms, a new acquisition), never by reversal. Why: the register's
    monthly history and the G/L stay identical month by month; the revaluation reversal works the same way.
12. **Dates.** Acquisitions and purchase credits may be dated before the asset's latest movement (a late invoice); the
    month's basis (decision 13) takes care of their timing. Disposals, write-downs and write-backs may not
    (`fixed-asset.backdated`). Write-downs and write-backs also need every month ending on or before their date, and
    changes of terms every month ending before their effective date, depreciated where something is due
    (`fixed-asset.depreciation-due`), so the judgment is made on the depreciated value.
13. **A month's basis** is the asset's cost, depreciation and write-downs from its movements dated on or before the
    month's last day (the disposal date for a partial month), plus the earlier months of the same command. So a
    movement counts in the month it is dated in, whenever it was entered, and never in an earlier month; a month in
    which the asset had no cost yet depreciates nothing (an invoice that arrives after the asset went into use). A
    month never takes more than the asset still has to depreciate over all its movements, so a purchase credit dated
    after an undepreciated month cannot take it below its residual value. Why: the depreciation of a month depends
    only on what is dated in or before it, not on when runs happened.
14. **A change of terms never reaches back.** It takes effect from the first day F of a month after the last
    depreciated month, needs every month before F that has something due depreciated first (decision 12), and moves
    the asset's depreciated-through to the day before F. So the months before F that had nothing due (book value at
    or below residual value: RTJ 5 p27 stops depreciation then and restarts it when the book value is above again)
    are never computed with the new terms. F must not be in a closed period.
15. **Purchase credit memos reduce cost prospectively.** A credit memo of an asset line (or a standalone one naming an
    asset) lowers the asset's cost from its date; the remaining months carry the change (decision 5). It is refused
    while it would bring cost below the depreciation and write-downs already booked
    (`fixed-asset.cost-below-depreciation`): reverse the run first, or post the credit to another account.
16. **Books.** Every value carries a book. In I1–I12 there is one book, `ACCOUNTING`, which posts to the general
    ledger. Memo books (for example a tax or group-reporting book) that compute their own depreciation without posting
    are I13 (Q2). Every contract carries `book` from I1, so I13 changes no contract. Why: Estonia taxes profit when it
    is distributed, not when it is earned ([EMTA](https://emta.ee/en/business-client/registration-business/non-residents-e-residents/tax-liabilities-companies)),
    so Estonian companies need no tax depreciation; other countries will.
17. **Who.** Agents may create assets, acquire, run depreciation and dispose (like `revaluation.post` and stock
    postings). Write-downs, write-backs and changes of terms are estimates: person only, with a reason
    (`fixed-assets.person-only`). Reversals need a reason. (Q1.)
18. **The close blocker is hard.** `depreciation.not-posted` blocks closing a month exactly when `depreciation.post`
    through its last day would post (would not refuse `depreciation.nothing-due`). Why: a month's depreciation belongs
    in that month (period-close, decided question 2: a computed period-end posting dated in the period; question 7 is
    the same test for project WIP). Catch-up can post it later, but then the closed month is wrong.
19. **Numbers.** Assets from the series kind `fixed-asset` (default series `FA`), postings from `fixed-asset-posting`
    (`FP`), runs from `depreciation` (`DEP`), through `numbering.series`. None is gapless (they are not invoices).
20. **One line pair per asset.** A run posts, per asset, the expense line and the accumulated depreciation line, both
    naming the asset; the expense line carries the asset's dimensions. So explain shows depreciation per asset and per
    department. A run takes at most 500 due assets (1,000 lines); a larger company runs per class.
21. **Capital goods on purchase tax lines.** A purchase line that names an asset puts its tax on tax lines of their
    own, marked `capitalGoods`, and a return line rule can select them. The concept is the VAT Directive's capital goods
    (Articles 187–189), not a country's; `Localization.EE` uses it for KMD box 5.2.
22. **No default useful lives in the Estonian pack.** The company sets its methods and rates in its accounting
    policies (RTJ 5 p28); a pack value would be a guess nobody chose. A class without a default life makes
    `fixed-asset.create` ask for one (`fixed-asset.useful-life-required`).

## Model

### Module

`NewDay.Modules.FixedAssets` registers commands, records, the asset ledger stream, document streams, sync rows, the
two decision rules, the `account.uses` provider, the close blocker provider, the scheduled input, explainers and reads.
It declares `fixed-assets.registered` (a slot packs gate their steps on, as `inventory.registered`). The kernel's
`CostObjectKinds` gains `FixedAsset = "fixed-asset"`; the id is the asset number.

### Classes and protected accounts

**`fixed-asset-class.set`** (`SetFixedAssetClass`) creates or changes a class. Record
`fixed-asset-class/{company}:{code}`, with versions.

```csharp
public enum DepreciationMethod { StraightLine, DecliningBalance, None }   // contract: straight-line, declining-balance, none

[ContractName("fixed-asset-class.set")]
public sealed record SetFixedAssetClass(
    Guid CommandId,
    string Code,                       // the shared code rule (A–Z, 0–9, '-', at most 20)
    string Name,
    string CostAccount,                // asset; no direct posting; protected
    string DepreciationAccount,        // asset; no direct posting; protected; not the cost account
    string ExpenseAccount,             // expense: depreciation
    string GainsAccount,               // income: gains on disposal
    string LossesAccount,              // expense: losses on disposal
    string? WriteDownAccount = null,   // expense: write-downs and write-backs; null = the expense account
    DepreciationMethod Method = DepreciationMethod.StraightLine,   // the default for new assets
    int? UsefulLifeMonths = null,      // the default for new assets
    decimal? DecliningRate = null) : Command(CommandId);   // percent a year, declining balance only
```

- **Cost and accumulated depreciation accounts**: they must exist and not be blocked, be of category asset, not allow
  direct posting (`fixed-asset-class.account-allows-direct-posting`, suggestion `account.update`), differ from each
  other, and have no use in `account.uses` other than this module's. Several classes may share them (the same use).
  Once a posting used a class, its two accounts cannot change (`fixed-asset-class.account-locked`); moving value to
  another account is a transfer (*Not in this spec*).
- **Expense, write-down, gains and losses accounts**: they must exist, not be blocked, be of the category above (expense
  or income), and have no use in `account.uses`. They may change at any time; the next posting uses the new ones.
- **Default terms** follow the asset terms' rules below.
- **`account.uses`.** The module provides every account any class version named as cost or accumulated depreciation
  account, from the append-only row `fixed-asset-account-uses/{company}` (an account named once stays protected, as
  inventory's). Finance then refuses `account.update` that turns direct posting on for them, and every other module's
  setup refuses them, with `account.in-use` (args `use`, `owner`).
- **The legacy balance.** The class record shows the warning `fixed-asset-class.unreferenced-balance` (args
  `account`, `balance`) for its cost or accumulated account when the account has lines without a cost object (journals
  from before the account was protected). It comes from explain by cost object (`AccountCostObjectBalancesAsync`) on
  the read side; no handler reads a balance.

### Assets

**`fixed-asset.create`** (`CreateFixedAsset`) and **`fixed-asset.update`** (`UpdateFixedAsset`). Record
`fixed-asset/{company}:{no}`, with versions.

```csharp
[ContractName("fixed-asset.create")]
public sealed record CreateFixedAsset(
    Guid CommandId,
    string Description,                 // at most 100
    string Class,
    string? No = null,                  // null: numbering.series kind "fixed-asset"
    string? SerialNo = null,
    DateOnly? InServiceDate = null,
    IReadOnlyList<DimensionValueRef>? Dimensions = null,   // as on purchase lines
    DepreciationMethod? Method = null,  // null: the class's
    int? UsefulLifeMonths = null,       // null: the class's
    decimal? DecliningRate = null,      // null: the class's
    decimal ResidualValue = 0m,
    DateOnly? DepreciationStart = null) : Command(CommandId);  // null: the start rule, once there is an in-service date

[ContractName("fixed-asset.update")]
public sealed record UpdateFixedAsset(
    Guid CommandId, string No,
    string? Description = null, string? Class = null, string? SerialNo = null, DateOnly? InServiceDate = null,
    IReadOnlyList<DimensionValueRef>? Dimensions = null,
    DepreciationMethod? Method = null, int? UsefulLifeMonths = null, decimal? DecliningRate = null,
    decimal? ResidualValue = null, DateOnly? DepreciationStart = null) : Command(CommandId);   // null keeps a value
```

- **Terms** (per book; the commands above set the `ACCOUNTING` book's): method; useful life 1–1200 months, required
  unless the method is `none`; declining rate above 0 and at most 100, required for and only for declining balance;
  residual value ≥ 0 at the currency's precision; depreciation start, the first day of a month, not before the first
  day of the in-service month.
- **The start.** When the command gives none, the method is not `none` and the asset has an in-service date, the
  handler asks `fixed-assets.depreciation-start` and stores the answer. Without an in-service date the start stays
  open, and the first acquisition decides it with its posting date as the in-service date (it is stored on that
  movement; reversing the acquisition clears it again). A given start without an in-service date is only checked to
  be the first of a month.
- **Locks.** The class cannot change once the asset has a movement (`fixed-asset.class-locked`). Terms and start
  cannot change once depreciation started in the book: a depreciation movement or brought-forward depreciation
  (`fixed-asset.terms-locked`, suggestion `fixed-asset.change-terms`). Description, serial number and dimensions may
  always change; new dimensions apply to later postings.
- **Status** (read side, the first that applies): `disposed`; `planned` (cost 0); `fully-depreciated` (method not
  `none`, book value at or below residual value); `active`.
- An asset under construction is an asset with method `none` that collects its costs; when it is ready,
  `fixed-asset.update` sets its method, life and start.

### Values, movements and documents

**The asset ledger** is the stream `fixed-asset-ledger/{company}:{no}`. Its events:

```csharp
public enum FixedAssetMovementKind { Acquisition, Opening, Credit, Depreciation, WriteDown, WriteBack, Disposal }
// contract: acquisition, opening, credit, depreciation, write-down, write-back, disposal

[ContractName("fixed-assets.movement-posted")]
public sealed record FixedAssetMovementPosted(
    string AssetNo,
    int Movement,                        // 1, 2, … per asset
    DateOnly PostingDate,
    FixedAssetMovementKind Kind,
    FixedAssetDocumentRef Document,      // kind (posting, depreciation, purchase-invoice, purchase-credit-memo) and number
    IReadOnlyList<FixedAssetBookChange> Books,
    int? Reverses = null);               // a reversal: the movement it undoes; same kind, changes negated

public sealed record FixedAssetBookChange(
    string Book,
    decimal Cost,                        // signed changes
    decimal Depreciation,
    decimal WriteDowns,
    DateOnly? DepreciatedThrough,        // after the movement: the last day of the last depreciated month
    DateOnly? DepreciationStart = null,  // decided by this movement (the first acquisition), else null
    IReadOnlyList<DepreciatedMonth>? Months = null);   // the months the rule computed, months of 0 left out; null for explicit amounts

public sealed record DepreciatedMonth(DateOnly Month, decimal Amount);   // Month: the first day

[ContractName("fixed-assets.terms-changed")]
public sealed record FixedAssetTermsChanged(string AssetNo, string Book, DateOnly EffectiveFrom, DateOnly? DepreciatedThrough);
```

- An acquisition with brought-forward depreciation, or with `opening: true`, has kind `opening`.
- Every movement also writes the row `fixed-asset-movement/{company}:{no}:{movement}` (written once, never changed)
  for the movement lists and the roll-forward.
- **Values per book** fold from the stream: cost, depreciation (accumulated), write-downs (net), book value = cost −
  depreciation − write-downs, depreciated-through, start, disposed. The **basis of a month** (decision 13) folds only
  movements dated on or before a given day.
- **Documents.** Acquisitions, disposals, write-downs and write-backs are postings numbered from `FP`: stream
  `fixed-asset-posting/{company}:{no}`, events `fixed-assets.posting-posted` (number, kind, asset, date, amounts,
  accounts) and `fixed-assets.posting-reversed`. Runs are numbered from `DEP`: stream `depreciation/{company}:{no}`,
  events `fixed-assets.depreciation-posted` (number, book, through date, classes, lines per asset with its months and
  amount, total) and `fixed-assets.depreciation-reversed`.
- An index row per company and book lists the active assets with their start, method and depreciated-through, so a run
  and the close blocker read O(active assets), not every asset.

**Due.** An asset is *due through* a month end E in a book when it is not disposed, its method is not `none`, its start
is on or before E, its depreciated-through is empty or before E, and, from its movements dated on or before E, its cost
is above zero and its book value above its residual value. Its *due months* are the months from the later of its
start's month and the month after its depreciated-through, to E's month. A due month's amount is the rule's answer on
the month's basis, capped at what the asset still has to depreciate over all its movements (decision 13).

**Changes of terms** (decision 14). `fixed-asset.change-terms` effective F (the first day of a month after
depreciated-through, not in a closed period, every month before F with something due depreciated) writes a record
version with the new terms and emits `fixed-assets.terms-changed` in the asset ledger, with depreciated-through moved
to the day before F. Every later month uses the new terms.

### Decision rules (ADR 0041)

Both are declared by the module as decision rules (bindable with `rule-binding.set`), asked with
`reads.Provide`, never called directly.

**1. `fixed-assets.depreciation-start`**

```csharp
[ContractName("fixed-assets.depreciation-start-request")]
public sealed record DepreciationStartRequest(
    CompanyId Company, string Book, string AssetNo, string Class, DateOnly InServiceDate) : IRuleRequest;

[ContractName("fixed-assets.depreciation-start-result")]
public sealed record DepreciationStartResult(DateOnly Start);

public static readonly ProviderSlot<DepreciationStartRequest, DepreciationStartResult> DepreciationStart =
    ProviderSlot.Chained<DepreciationStartRequest, DepreciationStartResult>(
        "fixed-assets.depreciation-start",
        r => new(r.InServiceDate.Day == 1 ? r.InServiceDate : FirstOfNextMonth(r.InServiceDate)),
        DepreciationStarts.Check);
```

- **Built-in rule:** the in-service date if it is the first of a month, else the first day of the next month.
- **Check** (results not from the built-in rule): the start is the first day of a month; it is not before the first
  day of the in-service month; it is at most 12 months after it. A failure is `kernel.rule-result-invalid`.
- **External replacement:** the command input `depreciationStart` (create, update): the rule is asked only when it is
  absent.
- Asked by `fixed-asset.create` and `fixed-asset.update` (in-service date given, no start, method not `none`) and by
  an asset's first acquisition (no start yet, method not `none`).

**2. `fixed-assets.depreciation`** — the amount of one asset, book and month.

```csharp
[ContractName("fixed-assets.depreciation-request")]
public sealed record DepreciationRequest(
    CompanyId Company, string Book, string AssetNo, string Class,
    DateOnly Month,               // the first day of the month
    DateOnly Through,             // the month's last day, or the disposal date for the part of a disposal month
    DepreciationMethod Method,
    int UsefulLifeMonths,         // 0 for none
    decimal? DecliningRate,
    decimal ResidualValue,
    DateOnly DepreciationStart,
    int MonthsElapsed,            // whole months from the start's month to Month (0 in the first month)
    decimal Cost,                 // the month's basis (decision 13)
    decimal Depreciation,
    decimal WriteDowns,
    int Decimals) : IRuleRequest; // the accounting currency's precision

[ContractName("fixed-assets.depreciation-result")]
public sealed record DepreciationResult(decimal Amount);
```

- **Built-in rule** (round = half away from zero to `Decimals`; BV = Cost − Depreciation − WriteDowns;
  D = BV − ResidualValue; left = UsefulLifeMonths − MonthsElapsed):
  1. method `none`, or `Through` before the month's last day (part of a month): 0;
  2. D ≤ 0: 0;
  3. left ≤ 1 (the last month, or past the end of the life): D;
  4. straight line: min(round(D ÷ left), D);
  5. declining balance: min(max(round(BV × DecliningRate ÷ 1200), round(D ÷ left)), D).
- **Check** (results not from the built-in rule): 0 ≤ Amount ≤ max(0, D), with at most `Decimals` decimals; else
  `kernel.rule-result-invalid`.
- **External replacement of the whole function:** `depreciation.post` takes explicit `amounts` per asset, checked the
  same way, and the rule is not asked for those assets. Statutory refinements are possible (a localization's tax book,
  I13) and none ships.
- Asked by `depreciation.post` (each due month), `fixed-asset.dispose` (catch-up months and the part of the disposal
  month) and the schedule read.

`purchase.asset-line` (I9) is not a decision rule: the class decides the account; nothing there is a company's
choice.

### Commands

| Command | Record | Who | Reason | Scope |
| --- | --- | --- | --- | --- |
| `fixed-asset-class.set` | `SetFixedAssetClass` | persons, agents | — | `fixed-assets.setup` |
| `fixed-asset.create` | `CreateFixedAsset` | persons, agents | — | `fixed-assets.post` |
| `fixed-asset.update` | `UpdateFixedAsset` | persons, agents | — | `fixed-assets.post` |
| `fixed-asset.change-terms` | `ChangeDepreciationTerms(assetNo, effectiveFrom, method?, usefulLifeMonths?, decliningRate?, residualValue?, book = ACCOUNTING)` | persons | required | `fixed-assets.post` |
| `fixed-asset.acquire` | `AcquireFixedAsset(assetNo, postingDate, cost, offsetAccount?, opening = false, accumulatedDepreciation = 0, description?)` | persons, agents | — | `fixed-assets.post` |
| `fixed-asset.dispose` | `DisposeFixedAsset(assetNo, postingDate, proceeds = 0, proceedsAccount?, description?)` | persons, agents | — | `fixed-assets.post` |
| `fixed-asset.write-down` | `WriteDownFixedAsset(assetNo, postingDate, amount, book = ACCOUNTING)` | persons | required | `fixed-assets.post` |
| `fixed-asset.write-back` | `WriteBackFixedAsset(assetNo, postingDate, amount, book = ACCOUNTING)` | persons | required | `fixed-assets.post` |
| `fixed-asset.reverse-posting` | `ReverseFixedAssetPosting(documentNo)` | persons, agents | required | `fixed-assets.post` |
| `depreciation.post` | `PostDepreciation(throughDate, book = ACCOUNTING, classes?, amounts?)`; `amounts`: `DepreciationAmountInput(assetNo, amount)` | persons, agents, schedules | — | `fixed-assets.post` |
| `depreciation.reverse` | `ReverseDepreciation(depreciationNo)` | persons, agents | required | `fixed-assets.post` |
| `depreciation-book.set` (I13) | `SetDepreciationBook(code, name)` | persons, agents | — | `fixed-assets.setup` |
| `fixed-asset.set-book-terms` (I13) | `SetFixedAssetBookTerms(assetNo, book, method, usefulLifeMonths?, decliningRate?, residualValue = 0, depreciationStart?, accumulatedDepreciation = 0)` | persons, agents | — | `fixed-assets.post` |

All are simulated (the form's live preview is the simulation), idempotent by command id, and labelled in English and
Estonian with hints and next steps on every error.

### Postings

Line texts: a line naming an asset `{document} {asset no} {description}`; any other line `{document} {account name}`.
Lines of zero are left out. Reversals negate the entry on the original's date, keeping number and kind.

1. **Acquisition** `FP-n`, kind `fixed-assets.acquisition`, dated `postingDate`. Cost account +cost `[asset]`. With
   brought-forward depreciation A: accumulated account −A `[asset]`, and the book's depreciated-through becomes the
   last day of the month before the posting date's month. Offset: ordinary — `offsetAccount` −(cost − A) (it must
   allow direct posting); `opening: true` — no offset account; cost account −cost and accumulated account +A, both
   without a cost object, so the legacy balance becomes the asset's.
2. **Depreciation** `DEP-n`, kind `fixed-assets.depreciation`, dated `throughDate`. Per asset with an amount: expense
   account +amount `[asset]` with the asset's dimensions, accumulated account −amount `[asset]`. A run whose amounts
   are all zero posts no entry; its number and events still record the months.
3. **Disposal** `FP-n`, kind `fixed-assets.disposal`, dated `postingDate`, one entry: the catch-up (expense +,
   accumulated −, as a run); accumulated account +(depreciation + write-downs) `[asset]`; cost account −cost `[asset]`;
   `proceedsAccount` +proceeds; gains account −(proceeds − book value) or losses account +(book value − proceeds)
   `[asset]` with the asset's dimensions.
4. **Write-down** `FP-n`, kind `fixed-assets.write-down`: write-down account +amount `[asset]` with dimensions,
   accumulated account −amount `[asset]`. **Write-back**, kind `fixed-assets.write-back`: the opposite.
5. **Purchase lines** (I9): Purchasing posts the line to the class's cost account `[asset]`, one journal line per
   asset line (never grouped with other lines), at the line's accounting amount, with the line's dimensions.

### Runs

`depreciation.post` through E (the last day of a month, `depreciation.date-not-month-end`; E's period is checked
first: `period.closed`, or `period.soft-closed` unless the soft close lists `depreciation.post`):
- takes every asset of the book (of `classes`, when given) due through E; none → `depreciation.nothing-due` (args
  `through`, `book`); more than 500 → `depreciation.too-many-assets` (args `count`, `limit`, suggestion: run per class);
- per due asset and due month in order, asks `fixed-assets.depreciation` on the month's basis and applies the cap; an
  asset in `amounts` gets that amount in total for its due months instead, and the rule is not asked (0 ≤ amount ≤
  book value − residual value, as of E and over all movements, whichever is lower; one entry per asset; the asset
  must be due);
- emits `fixed-assets.depreciation-posted` in `depreciation/{company}:DEP-n` and one `fixed-assets.movement-posted`
  (kind `depreciation`, depreciated-through E) per due asset, also for an amount of zero;
- posts the entry of *Postings* 2 for the `ACCOUNTING` book.

`depreciation.reverse` negates the entry on E, reverses each asset's movement and restores its depreciated-through. It
is refused while any of its assets has a later depreciation, disposal, write-down, write-back or change of terms
(`depreciation.later-postings`, args `asset`, `kind`, and `document` unless it is a change of terms).

**The scheduled input** of `depreciation.post` fills `throughDate` with the last day of the month before the
occurrence's month (in the schedule's zone), so a schedule on the 1st (`0 6 1 * *`) depreciates the month just ended.
When committed state shows nothing due through that day, it returns `Nothing(depreciation.nothing-due)` and the
occurrence is skipped. The pack creates no schedule; the person or an agent creates one with `schedule.create`.

### Period close

The module provides `period.close-blockers`: for the period [start, end], one hard blocker, subject the end date, error
`depreciation.not-posted` (field `start`, rule `depreciation-posted`, suggestion `depreciation.post`, args `through`
(the end date) and `count` (assets due)), exactly when an asset of the `ACCOUNTING` book is due through the end.
Year-end close asks the same slot for the year's last period (year-end-close decision 19), so a year cannot close with
December undepreciated. Memo books never block.

### Purchasing (I9)

- `PurchaseLine` gains `string? FixedAsset = null` (`[OptionalInContract]`, label *Fixed asset* / *Põhivara*, lookup
  `fixed-asset`), last. `PostedPurchaseLine` gains `FixedAsset`. `PostedPurchaseTaxLine` gains
  `bool CapitalGoods = false`; tax lines are grouped by category, rate, tax date and capital goods.
- Purchasing declares the chained slot `purchase.asset-line` (initial null; `PurchasingSlots.AssetLine`). Request:
  company, asset number, posting date, line field. Answer: the account, the cost object and the line text, or typed
  errors on the line's field. No provider → `purchase.asset-lines-unavailable`.
- An asset line names no account (`purchase.asset-line-account`) and no receipt, return or charge
  (`purchase.asset-line-receipt`).
- The module answers the slot (asset exists, not disposed; the class's cost account) and contributes to
  `purchase.post-invoice` (acquisition movements, document `purchase-invoice`), `purchase.post-credit-memo` and
  `purchase.post-standalone-credit-memo` (credit movements, document `purchase-credit-memo`), and
  `purchase.reverse-credit-memo` (the credit movements reversed). The first acquisition decides the start as in
  *Assets*.
- `TaxReturnLine` gains `bool CapitalGoods = false` (from the posted purchase tax line); `TaxReturnLineRule` gains
  `bool? CapitalGoods = null` (null: any line; true or false: only those lines).

### Read models

All lists are paged with list indexes (`paged-read-models.md`); reads of one book default to `ACCOUNTING`.

- **`fixed-asset.list`**: no., description, class, status, in-service date, start, method, life, cost, depreciation
  (with write-downs), book value, depreciated through. Filters `class`, `status`; search on no., description and serial
  number. Lookup `fixed-asset` (no. and description, not disposed).
- **The `fixed-asset` record**: the fields, terms and values per book, versions; related lists *Movements* and
  *Schedule*.
- **`fixed-asset.movements`**: per movement: date, document (with `[Link]`), kind, book, cost, depreciation and
  write-down changes, book value after, `reverses`.
- **`fixed-asset.schedule`** (asset, book): the months from the next undepreciated month for as long as the asset
  would be due on its current values (until the book value reaches the residual value or, after the end of the life,
  a month gives 0; at most 1,200 months), each with the amount and book value after, as the bound rule answers them
  on the read side (built-in when unbound).
- **`depreciation.list`** and the `depreciation` record (lines per asset with months and amounts, entry link,
  *Reverse*); **`fixed-asset-posting.list`** and the `fixed-asset-posting` record (*Reverse*).
- **`fixed-asset-class.list`** and the class record with its warnings.
- **`fixed-assets.register`** (as of a date, book, class?): per asset cost, depreciation, write-downs and book value
  from the movements dated on or before it; totals per class.
- **`fixed-assets.roll-forward`** (from, to, book, class?): per class, for cost and for accumulated depreciation
  (write-downs included): opening balance, acquisitions, brought forward, credits, depreciation, write-downs,
  write-backs, disposals, closing balance; and book value opening and closing. Reversals count in the column of what they
  reverse. Opening + movements = closing (FA211). It is the movement table of the fixed-asset note.
- **`fixed-assets.reconciliation`** (as of a date): per class account (cost and accumulated): the register's total,
  the G/L's balance with an asset reference, the G/L's balance without one, and the difference register − referenced
  (always 0; FA203).

### Scopes, agents, explain, web

- **Scopes** (`NewDayScopes`): `fixed-assets.setup` "Set up fixed asset classes and depreciation books"
  (`fixed-asset-class.*`, `depreciation-book.*`; *Fixed asset setup* / *Põhivara seadistus*) and `fixed-assets.post`
  "Create assets, post acquisitions, depreciation, disposals and write-downs, and reverse them" (`fixed-asset.*`,
  `depreciation.*`; *Fixed assets and depreciation* / *Põhivara ja kulum*). The seeded *Bookkeeping* set gains
  `fixed-asset.*` and `depreciation.*`.
- **Person only.** Executing `fixed-asset.write-down`, `fixed-asset.write-back` or `fixed-asset.change-terms` as an
  agent: `fixed-assets.person-only`. The generated tools say "person only".
- **Explain.** A line the module posts explains its asset, class, movement kind and document. The cost and accumulated
  accounts explain by cost object (ADR 0039), the unreferenced part separately. Purchase asset lines explain their
  asset too.
- **Web** (I12): see section 14.

### Errors

Every error has English and Estonian text and a next step. Kernel and Finance codes keep their meaning.

| Code | Field | Rule | Suggestion | Args |
| --- | --- | --- | --- | --- |
| `fixed-asset-class.code-invalid` | `code` | `code-format` | — | — |
| `fixed-asset-class.name-required` | `name` | `name-required` | — | — |
| `fixed-asset-class.not-found` | `class`, `classes[i]` | `class-exists` | `fixed-asset-class.set` | `class` |
| `fixed-asset-class.account-allows-direct-posting` | `costAccount`, `depreciationAccount` | `asset-account-protected` | `account.update` | `account` |
| `fixed-asset-class.account-category` | the account's field | `account-category` | — | `account`, `category`, `expected` |
| `fixed-asset-class.same-account` | `depreciationAccount` | `accounts-differ` | — | `account` |
| `fixed-asset-class.account-locked` | `costAccount`, `depreciationAccount` | `account-locked` | — | `class`, `account` |
| `fixed-asset-class.unreferenced-balance` (warning) | the account's field | `register-equals-ledger` | `fixed-asset.acquire` (opening) | `account`, `balance` |
| `account.not-found`, `account.blocked`, `account.no-direct-posting`, `account.in-use` | the account's field | Finance's | Finance's | Finance's |
| `period.closed`, `period.soft-closed`, `kernel.reason-required`, `kernel.rule-result-invalid`, `dimension.value-not-found` | the date's or input's field | the kernel's | the kernel's | the kernel's |
| `fixed-asset.not-found` | `assetNo`, `no`, `amounts[i].assetNo`, `lines[i].fixedAsset` | `asset-exists` | `fixed-asset.create` | `asset` |
| `fixed-asset.exists` | `no` | `asset-unique` | — | `asset` |
| `fixed-asset.no-invalid` | `no` | `code-format` | — | — |
| `fixed-asset.description-required` | `description` | `description-required` | — | — |
| `fixed-asset.useful-life-required` | `usefulLifeMonths` | `life-required` | `fixed-asset-class.set` | `class` |
| `fixed-asset.useful-life-invalid` | `usefulLifeMonths` | `life-range` | — | `min` 1, `max` 1200 |
| `fixed-asset.rate-required` / `fixed-asset.rate-invalid` / `fixed-asset.rate-not-used` | `decliningRate` | `rate-for-declining-balance` | — | — |
| `fixed-asset.residual-invalid` | `residualValue` | `residual-range` | — | — |
| `fixed-asset.start-not-month-start` | `depreciationStart` | `start-first-of-month` | — | `start` |
| `fixed-asset.start-before-in-service` | `depreciationStart` | `start-after-in-service` | — | `start`, `inServiceDate` |
| `fixed-asset.effective-not-month-start` | `effectiveFrom` | `effective-first-of-month` | — | `effectiveFrom` |
| `fixed-asset.class-locked` | `class` | `class-locked` | — | `asset` |
| `fixed-asset.terms-locked` | the term's field | `terms-locked` | `fixed-asset.change-terms` | `asset` |
| `fixed-asset.terms-not-started` | `assetNo` | `terms-after-start` | `fixed-asset.update` | `asset` |
| `fixed-asset.terms-unchanged` | `assetNo` | `terms-change` | — | — |
| `fixed-asset.effective-before-depreciated` | `effectiveFrom` | `effective-after-depreciated` | — | `depreciatedThrough` |
| `fixed-asset.cost-invalid` / `fixed-asset.amount-invalid` / `fixed-asset.proceeds-invalid` | `cost` / `amount` / `proceeds` | `amount-range` | — | — |
| `fixed-asset.offset-required` / `fixed-asset.offset-not-used` | `offsetAccount` | `offset-unless-opening` | — | — |
| `fixed-asset.accumulated-invalid` | `accumulatedDepreciation` | `accumulated-range` | — | `cost` |
| `fixed-asset.accumulated-not-first` | `accumulatedDepreciation` | `brought-forward-once` | — | `asset` |
| `fixed-asset.accumulated-before-start` | `accumulatedDepreciation` | `brought-forward-after-start` | — | `start` |
| `fixed-asset.proceeds-account-required` | `proceedsAccount` | `proceeds-account` | — | — |
| `fixed-asset.not-acquired` | `assetNo` | `asset-acquired` | `fixed-asset.acquire` | `asset` |
| `fixed-asset.disposed` | `assetNo`, `lines[i].fixedAsset` | `asset-active` | `fixed-asset.reverse-posting` | `asset`, `document` |
| `fixed-asset.backdated` | `postingDate` | `forward-dated` | the reversal of the later document | `lastDate`, `lastDocument` |
| `fixed-asset.depreciation-due` | `postingDate`, `effectiveFrom` | `depreciated-first` | `depreciation.post` | `through` |
| `fixed-asset.write-down-exceeds-book-value` | `amount` | `book-value-cap` | — | `bookValue` |
| `fixed-asset.write-back-exceeds-write-downs` | `amount` | `write-downs-cap` | — | `writeDowns` |
| `fixed-asset.cost-below-depreciation` | `invoiceNo`, `lines[i].fixedAsset` | `cost-covers-depreciation` | `depreciation.reverse` | `asset`, `cost`, `depreciation` |
| `fixed-asset.posting-not-found` / `fixed-asset.posting-already-reversed` | `documentNo` | `posting-exists` / `reverse-once` | — | `document` |
| `fixed-asset.later-postings` | `documentNo` | `reverse-latest-first` | the reversal of the later document | `asset`, `kind`, `document` |
| `fixed-assets.person-only` | — | `person-only` | — | — |
| `depreciation.date-not-month-end` | `throughDate` | `month-end` | — | `date` |
| `depreciation.nothing-due` | `throughDate` | `something-due` | — | `through`, `book` |
| `depreciation.too-many-assets` | `classes` | `run-size` | `depreciation.post` per class | `count`, `limit` |
| `depreciation.amount-not-due` / `depreciation.amount-duplicate` | `amounts[i].assetNo` | `amount-for-due-asset` / `amount-once` | — | `asset` |
| `depreciation.amount-invalid` | `amounts[i].amount` | `amount-range` | — | `max` |
| `depreciation.not-found` / `depreciation.already-reversed` | `depreciationNo` | `run-exists` / `reverse-once` | — | `no` |
| `depreciation.later-postings` | `depreciationNo` | `reverse-latest-first` | the reversal of the later document | `asset`, `kind`, `document` |
| `depreciation.not-posted` (close blocker, hard) | `start` | `depreciation-posted` | `depreciation.post` | `through`, `count` |
| `purchase.asset-lines-unavailable` | `lines[i].fixedAsset` | `asset-provider` | — | — |
| `purchase.asset-line-account` / `purchase.asset-line-receipt` | `lines[i].account` / `lines[i].receiptNo` | `asset-line-from-class` | — | — |
| `depreciation-book.not-found` / `depreciation-book.code-reserved` (I13) | `book` / `code` | `book-exists` / `book-code` | `depreciation-book.set` | `book` |

## Givens

- Company C in EUR (2 decimals). Fiscal years 2026 and 2027 of twelve monthly periods; every period up to December
  2026 is closed, 2027 is open unless a scenario says otherwise. Number series `FA` (prefix `FA-`, width 4), `FP`
  (`FP-`), `DEP` (`DEP-`). No country pack: the test creates the accounts.
- Accounts: 1020 *Bank* (asset); 1310 *Input VAT* (asset); 1700 *Machinery*, 1750 *Land*, 1790 *Accumulated
  depreciation*, 1800 *Software*, 1890 *Accumulated amortisation* (assets, no direct posting); 2100 *Payables*
  (liability, control); 2900 *Retained earnings* (equity); 3110 *Gains on disposal* (income); 4000 *Purchases*, 4300
  *Depreciation*, 4310 *Write-downs*, 4610 *Losses on disposal* (expenses).
- Dimension DEPT with values OPS and SALES. Person ANNA (scopes `fixed-assets.setup`, `fixed-assets.post`,
  `ledger.post`, `setup.admin`) posts unless a scenario says otherwise; agent BOT has `fixed-assets.post`.
- **Classes** (as in FA1–FA2): **MACHINES** *Machinery*: 1700 / 1790, expense 4300, write-downs 4310, gains 3110, losses 4610,
  straight line, 36 months. **LAND** *Land*: 1750 / 1790, the same P&L accounts, method `none`. **SOFTWARE**
  *Software*: 1800 / 1890, the same P&L accounts, straight line, 24 months.
- **Assets** (created as in FA20) and their **acquisitions** (posted as in FA40), all against 1020:

| | No. | Description | Class | In service | Terms | Start | Acquisition |
| --- | --- | --- | --- | --- | --- | --- | --- |
| A1 | FA-0001 | Lathe, `{DEPT OPS}` | MACHINES | 2027-01-15 | class (SL 36) | 2027-02-01 | FP-1, 2027-01-15, 3,600.00 |
| A2 | FA-0002 | Laptop | MACHINES | 2027-02-01 | class (SL 36) | 2027-02-01 | FP-2, 2027-02-01, 1,000.00 |
| A3 | FA-0003 | Forklift | MACHINES | 2027-01-31 | declining 40 %, 60 months, residual 2,000.00 | 2027-02-01 | FP-3, 2027-01-31, 12,000.00 |
| A4 | FA-0004 | Plot | LAND | 2027-01-10 | none | — | FP-4, 2027-01-10, 50,000.00 |
| A5 | FA-0005 | ERP licence | SOFTWARE | 2027-03-01 | class (SL 24) | 2027-03-01 | FP-5, 2027-03-01, 2,400.00 |

- **DEP-1** is the run through 2027-02-28 (FA81), **DEP-2** the run through 2027-03-31 (FA82). After both: A1 cost
  3,600.00, depreciation 200.00, book value 3,400.00; A2 1,000.00 / 55.56 / 944.44; A3 12,000.00 / 786.67 /
  11,213.33; A5 2,400.00 / 100.00 / 2,300.00; all depreciated through 2027-03-31.

## 1. Classes and protected accounts (I1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA1 | Accounts only | `fixed-asset-class.set` MACHINES as in Givens | Record `fixed-asset-class/C:MACHINES` version 1. `account.uses` lists 1700 (`fixed-asset-cost`) and 1790 (`fixed-asset-depreciation`), owner `fixed-assets`, no direct posting |
| FA2 | FA1 | Set LAND (1750 / 1790) and SOFTWARE (1800 / 1890) | Both commit; 1790 is shared by MACHINES and LAND (the same use). `account.uses` lists 1700, 1750, 1800 and 1790, 1890 |
| FA3 | Accounts only | MACHINES with cost account 1020 (direct posting) | `fixed-asset-class.account-allows-direct-posting` (`costAccount`, args `account` 1020, suggestion `account.update`) |
| FA4 | Accounts only | MACHINES with depreciation account 1700 | `fixed-asset-class.same-account` (`depreciationAccount`) |
| FA5 | A test module lists 1510 in `account.uses` (use `test-use`, owner `test`, no direct posting) | MACHINES with cost account 1510; with expense account 1510 | `account.in-use` (`costAccount`, args `use` `test-use`, `owner` `test`); the same on `expenseAccount` |
| FA6 | Accounts only | Cost account 9999; cost account 1700 blocked | `account.not-found` (`costAccount`); `account.blocked` (`costAccount`) |
| FA7 | Accounts only | Cost account 4300; expense account 3110; gains account 4300 | `fixed-asset-class.account-category` (`costAccount`, args `account` 4300, `category` expense, `expected` asset); the same on `expenseAccount` (expected expense) and `gainsAccount` (expected income) |
| FA8 | FA1 | `account.update` 1700 with direct posting on | `account.in-use` (`directPosting`, args `use` `fixed-asset-cost`, `owner` `fixed-assets`) |
| FA9 | FA1 | MACHINES again with expense 4310; then with cost account 1750 | Version 2 (expense 4310); version 3 (cost 1750): nothing posted yet, so the accounts may change. 1700 stays in `account.uses` (append-only) |
| FA10 | Givens and FP-1 | MACHINES with cost account 1750; with depreciation account 1890; with losses account 4300 | `fixed-asset-class.account-locked` (`costAccount`, args `class` MACHINES, `account` 1700); the same on `depreciationAccount`; the losses account changes (version 2) |
| FA11 | Accounts only | Code `machines!`; name empty; method declining balance without rate; life 0; rate 20 with straight line | `fixed-asset-class.code-invalid` (`code`); `fixed-asset-class.name-required` (`name`); `fixed-asset.rate-required` (`decliningRate`); `fixed-asset.useful-life-invalid` (`usefulLifeMonths`); `fixed-asset.rate-not-used` (`decliningRate`) |
| FA12 | A journal of 2026-11-30 (while 1700 and 1790 allowed direct posting): 1700 +30,000.00, 1790 −12,000.00, 2900 −18,000.00; then both turned off direct posting | FA1; read the MACHINES record | Warnings `fixed-asset-class.unreferenced-balance` (args `account` 1700, `balance` 30000.00) and (`account` 1790, `balance` −12000.00) |
| FA13 | Accounts only | Simulate FA1 | The same record version and `account.uses` change are returned; nothing is written |
| FA14 | ANNA without `fixed-assets.setup`; BOT (only `fixed-assets.post`) | FA1 by ANNA; FA1 by BOT | 403 `auth.missing-scope` both times |
| FA15 | FA1 | Read `fixed-asset-class.list` | MACHINES with its accounts, method and life |

## 2. Assets (I2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA20 | Classes | `fixed-asset.create` "Lathe", MACHINES, in service 2027-01-15, dimensions DEPT OPS | FA-0001 (series `FA`). Record `fixed-asset/C:FA-0001` version 1: book `ACCOUNTING` straight line, 36 months, residual 0.00, start 2027-02-01 (the rule). Status `planned` |
| FA21 | Classes | Create with in service 2027-02-01 | Start 2027-02-01 (the first of a month is kept) |
| FA22 | Classes; a bound test rule that answers 2027-06-01 | Create with in service 2027-01-15 and `depreciationStart` 2027-03-01 | Start 2027-03-01; the rule was not asked |
| FA23 | Classes | Create without in-service date | No start; the list shows the start empty |
| FA24 | Classes; a bound rule "same month" (answers the first of the in-service month) | Create with in service 2027-01-15; then a bound rule answering 2027-01-15; then one answering 2026-12-01; then 2028-02-01 | Start 2027-01-01. Then `kernel.rule-result-invalid` three times: not the first of a month; before the in-service month; more than 12 months after it |
| FA25 | Classes | Create with `no` `LATHE-1`; again with `LATHE-1`; with `no` `lathe 1` | LATHE-1. Then `fixed-asset.exists` (`no`); `fixed-asset.no-invalid` (`no`) |
| FA26 | Classes; a class OTHER without default life | Create: class XYZ; no description; start 2027-02-15; start 2026-12-01 with in service 2027-01-15; residual −1.00; class OTHER without life | `fixed-asset-class.not-found` (`class`); `fixed-asset.description-required`; `fixed-asset.start-not-month-start` (`depreciationStart`); `fixed-asset.start-before-in-service` (args `inServiceDate` 2027-01-15); `fixed-asset.residual-invalid`; `fixed-asset.useful-life-required` (`usefulLifeMonths`, suggestion `fixed-asset-class.set`) |
| FA27 | Classes | Create "Plot" in LAND | Method `none`, no life needed, no start |
| FA28 | FA20 | `fixed-asset.update` FA-0001 description "CNC lathe", serial `SN-77`, class SOFTWARE; then FP-1; then class MACHINES | Version 2 with all three. After FP-1: `fixed-asset.class-locked` (`class`) |
| FA29 | Givens (FP-1, no run) | Update FA-0001 life 48, in service 2027-01-20; after DEP-1, life 48 | Version with life 48; the rule is asked again: start 2027-02-01. After DEP-1: `fixed-asset.terms-locked` (`usefulLifeMonths`, suggestion `fixed-asset.change-terms`) |
| FA30 | Classes | Create with dimension DEPT value XYZ | `dimension.value-not-found` (`dimensions[0].value`) |
| FA31 | Classes | Simulate FA20 | The record and the number preview FA-0001; nothing written; the next real asset is FA-0001 |
| FA32 | Givens | `fixed-asset.list` with search "lat"; filter class LAND; lookup `fixed-asset` "for" | FA-0001 Lathe; FA-0004 Plot; FA-0003 Forklift |

## 3. Acquisitions (I3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA40 | Classes, A1 created | `fixed-asset.acquire` FA-0001, 2027-01-15, cost 3,600.00, offset 1020 | FP-1. `fixed-assets.posting-posted` (FP-1, acquisition) in `fixed-asset-posting/C:FP-1`. Movement 1 on FA-0001: acquisition, cost +3,600.00, document `posting` FP-1. Entry FP-1, 2027-01-15, kind `fixed-assets.acquisition`: 1700 +3,600.00 [FA-0001] (`FP-1 FA-0001 Lathe`), 1020 −3,600.00 (`FP-1 Bank`). Status `active`, book value 3,600.00 |
| FA41 | FA40, A2–A5 created | Their acquisitions as in Givens | FP-2 to FP-5. FA-0004's entry is on 1750; FA-0005's on 1800 |
| FA42 | FA40 | Acquire FA-0001, 2027-01-20, 400.00 (an improvement) | FP-2; cost 4,000.00; two movements |
| FA43 | FA12's journal (unreferenced 30,000.00 and −12,000.00); FA-0006 *Delivery van*, MACHINES, 60 months, in service and start 2025-01-01 | Acquire FA-0006, 2027-01-01, cost 30,000.00, accumulated 12,000.00, `opening` | FP-1. Movement 1: kind `opening`, cost +30,000.00, depreciation +12,000.00, depreciated through 2026-12-31. Entry: 1700 +30,000.00 [FA-0006], 1700 −30,000.00, 1790 −12,000.00 [FA-0006], 1790 +12,000.00. Unreferenced balances 0.00; the warnings are gone. Book value 18,000.00 |
| FA44 | FA-0006 as in FA43, no legacy balance | Acquire 2027-01-01, cost 30,000.00, accumulated 12,000.00, offset 2900 | Entry: 1700 +30,000.00 [FA-0006], 1790 −12,000.00 [FA-0006], 2900 −18,000.00. Kind `opening` |
| FA45 | FA-0006 as in FA43, no legacy balance | The same with `opening` | Entry as FA43; 1700 and 1790 now have unreferenced balances −30,000.00 and +12,000.00, shown by the class warning (as inventory's opening receipt without a legacy balance) |
| FA46 | Classes, A1 | Acquire: cost 0, −1.00, 1.001; no offset; `opening` with offset 1020; offset 1790; asset FA-0099; accumulated 3,600.01 dated 2027-03-01; dated 2026-12-15 | `fixed-asset.cost-invalid` (`cost`) ×3; `fixed-asset.offset-required` (`offsetAccount`); `fixed-asset.offset-not-used`; `account.no-direct-posting` (`offsetAccount`); `fixed-asset.not-found` (`assetNo`); `fixed-asset.accumulated-invalid` (args `cost` 3600.00); `period.closed` (`postingDate`) |
| FA47 | FA40 | Acquire FA-0001 2027-03-01, 100.00 with accumulated 10.00 | `fixed-asset.accumulated-not-first` (`accumulatedDepreciation`) |
| FA48 | A1 created (start 2027-02-01); FA-0006 as in FA43, no legacy balance | Acquire FA-0001 2027-01-15, 3,600.00 with accumulated 100.00; acquire FA-0006 2027-01-01, 30,000.00, offset 2900, nothing brought forward; run through 2027-01-31 | `fixed-asset.accumulated-before-start` (`accumulatedDepreciation`, args `start` 2027-02-01). The van's acquisition posts: its months 2025-01 to 2026-12 had no cost (decision 13), and the run gives it 30,000.00 ÷ 36 = 833.33. An asset with a history brings it forward (FA44) |
| FA49 | A7 FA-0007 *Laptop 2*, MACHINES, no in-service date | Acquire 2027-02-10, 1,200.00, offset 1020 | Movement 1 records start 2027-03-01 (the rule, in service = 2027-02-10) |
| FA50 | Givens and DEP-1 | Acquire FA-0001 dated 2027-02-10 (before DEP-1's date), 360.00 | FP-6 posts (acquisitions may be backdated). Cost 3,960.00. The next run through 2027-03-31 gives FA-0001 (3,960.00 − 100.00) ÷ 35 = 110.29 |
| FA51 | FA40 | `fixed-asset.reverse-posting` FP-1, reason "Wrong asset" | `fixed-assets.posting-reversed` (FP-1). Movement 2: acquisition, cost −3,600.00, `reverses` 1. Entry FP-1, 2027-01-15, kind `fixed-assets.acquisition`: 1700 −3,600.00 [FA-0001], 1020 +3,600.00. Status `planned` |
| FA52 | Givens and DEP-1 | Reverse FP-1 | `fixed-asset.later-postings` (`documentNo`, args `asset` FA-0001, `kind` `depreciation`, `document` DEP-1, suggestion `depreciation.reverse`) |
| FA53 | FA51 | Reverse FP-1 again; reverse FP-99; reverse without reason; FA40 with January closed, then reverse FP-1 | `fixed-asset.posting-already-reversed`; `fixed-asset.posting-not-found`; `kernel.reason-required`; `period.closed` |
| FA54 | FA43 | Reverse FP-1 (the opening) | The entry is negated; the unreferenced balances and the class warnings are back (30,000.00, −12,000.00) |

FA40–FA54 are also simulated and retried with the same command id (a duplicate: one posting, one entry, series `FP`
does not advance). Explain of the 1700 balance after FA40: by cost object FA-0001 3,600.00, unreferenced 0.00; the line
explains asset FA-0001, class MACHINES, movement `acquisition`, document FP-1.

## 4. The depreciation rule and the schedule (I4)

Pure tests of the built-in rule (request fields not named are as the asset's), then the read.

| # | Request | Then |
| --- | --- | --- |
| FA60 | A1: straight line, 36, cost 3,600.00, nothing depreciated, month 2027-02 | 100.00 |
| FA61 | A2: straight line, 36, cost 1,000.00, month by month on the result | Months 1–21: 27.78; 22: 27.77; then alternating 27.78 and 27.77; month 35: 27.78 (book value 27.77); month 36: 27.77 (book value 0.00). The 36 amounts sum to 1,000.00 |
| FA62 | A3: declining 40 %, 60 months, residual 2,000.00, cost 12,000.00, month by month | Month 1: 400.00 (12,000.00 × 40 ÷ 1200; straight line would be 166.67); 2: 386.67; 3: 373.78; 52: 70.99 (book value 2,058.59); 53: 58.59 (the rest down to residual; book value 2,000.00); 54: 0 |
| FA63 | A4: method `none` | 0 |
| FA64 | A1, month 2027-06, `Through` 2027-06-15 | 0 (part of a month) |
| FA65 | Straight line 36, `MonthsElapsed` 36, book value 50.00, residual 0 | 50.00 (past the end of the life: the rest) |
| FA66 | Book value 2,000.00, residual 2,000.00 | 0 |
| FA67 | A1; a bound rule answering −1.00; 3,600.01; 33.333 | `kernel.rule-result-invalid` each time (below 0; above book value − residual 3,600.00; more than 2 decimals) |
| FA68 | Givens (FP-2) | `fixed-asset.schedule` FA-0002 | 36 rows: 2027-02 27.78 (book value 972.22) … 2027-10 27.78 (749.98) … 2030-01 27.77 (0.00) |
| FA69 | Givens | Schedule FA-0004; schedule FA-0001 with a bound rule answering 50.00 | No rows; 2027-02 50.00, 2027-03 50.00, … (72 rows, the rule's answers until the book value reaches 0) |
| FA70 | Any request | No binding | The slot answers exactly what the built-in rule does (also FA213) |

## 5. Depreciation runs (I5)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA80 | Givens without runs | `depreciation.post` through 2027-01-31 | `depreciation.nothing-due` (`throughDate`, args `through` 2027-01-31, `book` ACCOUNTING): every start is February or later, A4 has no method |
| FA81 | Givens without runs | Through 2027-02-28 | DEP-1. `fixed-assets.depreciation-posted`: FA-0001 100.00 (2027-02), FA-0002 27.78, FA-0003 400.00; total 527.78. Movements: kind `depreciation`, depreciated through 2027-02-28. Entry DEP-1, 2027-02-28, kind `fixed-assets.depreciation`: 4300 +100.00 [FA-0001] {DEPT OPS} (`DEP-1 FA-0001 Lathe`), 1790 −100.00 [FA-0001], 4300 +27.78 [FA-0002], 1790 −27.78 [FA-0002], 4300 +400.00 [FA-0003], 1790 −400.00 [FA-0003] |
| FA82 | FA81 | Through 2027-03-31 | DEP-2: FA-0001 100.00, FA-0002 27.78, FA-0003 386.67, FA-0005 100.00 (4300 +100.00 [FA-0005], 1890 −100.00 [FA-0005]); total 614.45 |
| FA83 | Givens without runs | Through 2027-03-31 | DEP-1 catches up: FA-0001 200.00 (2027-02 100.00, 2027-03 100.00), FA-0002 55.56 (27.78, 27.78), FA-0003 786.67 (400.00, 386.67), FA-0005 100.00; total 1,142.23 = 527.78 + 614.45, one entry dated 2027-03-31 |
| FA84 | FA81 | Through 2027-02-28 again (a new command id) | `depreciation.nothing-due` |
| FA85 | Givens | Through 2027-02-27 | `depreciation.date-not-month-end` (`throughDate`, args `date` 2027-02-27) |
| FA86 | Givens without runs | Through 2027-03-31 with `classes` [SOFTWARE]; then through 2027-03-31 without classes | DEP-1: FA-0005 100.00 only. DEP-2: FA-0001 200.00, FA-0002 55.56, FA-0003 786.67 |
| FA87 | Givens without runs | Through 2027-02-28 with `amounts` [FA-0002 30.00]; then through 2027-03-31 | DEP-1: FA-0001 100.00, FA-0002 30.00 (explicit, no months), FA-0003 400.00; total 530.00. DEP-2: FA-0002 (1,000.00 − 30.00) ÷ 35 = 27.71 |
| FA88 | Givens without runs | Through 2027-02-28 with amounts: [FA-0004 10.00]; [FA-0001 3,600.01]; [FA-0001 −1.00]; [FA-0001 1.00, FA-0001 2.00]; [FA-0099 1.00]; `classes` [XYZ] | `depreciation.amount-not-due` (`amounts[0].assetNo`); `depreciation.amount-invalid` (`amounts[0].amount`, args `max` 3600.00) ×2; `depreciation.amount-duplicate` (`amounts[1].assetNo`); `fixed-asset.not-found`; `fixed-asset-class.not-found` (`classes[0]`) |
| FA89 | Givens without runs | Simulate FA81 | The same events, movements and entry, number preview DEP-1; nothing written; the next real run is DEP-1 |
| FA90 | FA81 committed | FA81 again with its command id | A duplicate: one DEP-1, one entry |
| FA91 | Givens; February soft-closed allowing only `depreciation.post`; then February closed | FA81; acquire FA-0002 dated 2027-02-15; after closing, through 2027-02-28 | DEP-1 posts into the soft-closed month; the acquisition is refused `period.soft-closed`; after closing: `period.closed` (`throughDate`) |
| FA92 | FA82 | `depreciation.reverse` DEP-2, reason "Run twice by mistake"; then through 2027-03-31 | `fixed-assets.depreciation-reversed` (DEP-2). FA-0001, -0002, -0003 and -0005 get movements that reverse DEP-2's (`reverses`); depreciated through back to 2027-02-28 (FA-0005: none). Entry DEP-2 negated on 2027-03-31. Then DEP-3 posts exactly DEP-2's lines |
| FA93 | FA82 | Reverse DEP-1 | `depreciation.later-postings` (`depreciationNo`, args `asset` FA-0001, `kind` `depreciation`, `document` DEP-2) |
| FA94 | FA92 | Reverse DEP-2 again; reverse DEP-9; reverse DEP-1 without reason; reverse DEP-1 with March and February closed | `depreciation.already-reversed`; `depreciation.not-found`; `kernel.reason-required`; `period.closed` |
| FA95 | Givens without runs; schedule `fixed-assets-monthly` `0 6 1 * *` in Europe/Tallinn, step `depreciation.post` with arguments `{}`, saved by ANNA | The occurrence of 2027-03-01 06:00; then of 2027-04-01 after DEP-2 was posted by hand | The input fills `throughDate` 2027-02-28: DEP-1 as FA81, run as ANNA. Then nothing is due through 2027-03-31: the occurrence is skipped with `depreciation.nothing-due` |
| FA96 | 501 assets due through 2027-02-28: 499 of MACHINES, 2 of SOFTWARE | Through 2027-02-28; then with `classes` [MACHINES]; then with `classes` [SOFTWARE] | `depreciation.too-many-assets` (`classes`, args `count` 501, `limit` 500); then a run of 499 assets and one of 2 |
| FA97 | Givens, DEP-1, February closed; a press FA-0006, MACHINES, in service and start 2027-02-01, acquired 2027-03-05 for 7,200.00 (the invoice came late) | Through 2027-03-31 | DEP-2 as FA82 plus FA-0006 205.71; total 820.16. February had no cost yet and gives 0.00 (decision 13); March gives 7,200.00 ÷ 35, the months left of a life that still ends in January 2030 |
| FA98 | FA43 | Through 2027-01-31 | DEP-1: FA-0006 500.00 ((30,000.00 − 12,000.00) ÷ (60 − 24)) |
| FA99 | Givens with fiscal years through 2030; every asset depreciated through 2030-01-31 | Read FA-0002; run through 2030-02-28 | FA-0002 book value 0.00, status `fully-depreciated` (so are FA-0001 and FA-0005); the run takes FA-0003 only |

## 6. Close (I6)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA100 | Givens without runs; January closed | `period.close` February | Refused. `errors[0]`: `period.close-blocked` (`start`, rule `depreciation-posted`, suggestion `depreciation.post`, args `from` 2027-02-01, `to` 2027-02-28, `count` 1, `blockers` `depreciation.not-posted`); `errors[1]`: `depreciation.not-posted` (`start`, args `through` 2027-02-28, `count` 3). Nothing written |
| FA101 | Givens without runs | `period.close` January | Closes: nothing is due through 2027-01-31 |
| FA102 | Givens and FA81 | `period.close` February | Closes |
| FA103 | FA102 and DEP-2; then the press of FA97 acquired 2027-03-05 | `period.close` March; `depreciation.post` through 2027-03-31; `period.close` March | Refused with `depreciation.not-posted` (args `count` 1); DEP-3: FA-0006 205.71 only; March closes |
| FA104 | Only FA-0004 (land) | `period.close` February | Closes: land is never due |
| FA105 | Givens and the year-end setup; every 2027 month through November depreciated and closed; December open and not depreciated | `year-end.close` 2027 | Refused: `year-end.close-blocked` (`start`, rule `depreciation-posted`, args `blockers` `depreciation.not-posted`), then `depreciation.not-posted` (args `through` 2027-12-31) |

## 7. Disposals (I7)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA110 | Givens, DEP-1, DEP-2 | `fixed-asset.dispose` FA-0001, 2027-06-15, proceeds 3,000.00 to 1020 | FP-6. Movements: 4, depreciation 200.00 (2027-04 100.00, 2027-05 100.00; June is a part month: 0), depreciated through 2027-05-31; 5, disposal: cost −3,600.00, depreciation −400.00. Entry FP-6, 2027-06-15, kind `fixed-assets.disposal`: 4300 +200.00 [FA-0001] {DEPT OPS}, 1790 −200.00 [FA-0001], 1790 +400.00 [FA-0001], 1700 −3,600.00 [FA-0001], 1020 +3,000.00, 4610 +200.00 [FA-0001] {DEPT OPS} (book value 3,200.00 − proceeds 3,000.00). Status `disposed` |
| FA111 | Givens, DEP-1, DEP-2 | Dispose FA-0001 2027-05-31, proceeds 3,500.00 to 1020 | Catch-up 200.00 (April, May); book value 3,200.00; gain 300.00: 3110 −300.00 [FA-0001] {DEPT OPS} |
| FA112 | Givens, DEP-1, DEP-2 | Dispose FA-0002 2027-03-31 without proceeds (scrapped) | No catch-up (depreciated through March). Entry: 1790 +55.56, 1700 −1,000.00, 4610 +944.44, all [FA-0002] |
| FA113 | Givens | Dispose FA-0004 2027-09-30, proceeds 55,000.00 to 1020 | 1750 −50,000.00 [FA-0004], 1020 +55,000.00, 3110 −5,000.00 [FA-0004]; no depreciation lines |
| FA114 | Givens, runs through 2027-06-30 | Dispose FA-0001 2027-06-30, proceeds 3,000.00 | No catch-up; depreciation 500.00 removed; book value 3,100.00; loss 100.00 |
| FA115 | Givens, runs through 2027-06-30 | Dispose FA-0001 2027-05-15; proceeds −1.00; proceeds 10.00 without account; proceeds account 1700; FA-0007 never acquired; FA-0001 twice; dated 2027-06-30 with June closed | `fixed-asset.backdated` (`postingDate`, args `lastDate` 2027-06-30, `lastDocument` DEP-5); `fixed-asset.proceeds-invalid`; `fixed-asset.proceeds-account-required`; `account.no-direct-posting` (`proceedsAccount`); `fixed-asset.not-acquired`; `fixed-asset.disposed`; `period.closed` |
| FA116 | FA110's givens; a bound rule that prorates a part month by days (June 1–15: 15/30 of 100.00 = 50.00) | FA110 | Catch-up 250.00; book value 3,150.00; loss 150.00 |
| FA117 | FA110 | Through 2027-06-30; `period.close` June | FA-0001 is not due; June closes with no FA-0001 blocker |
| FA118 | FA110 | `fixed-asset.reverse-posting` FP-6, reason "Sale cancelled" | Movements 6 and 7 reverse 5 and 4. Entry FP-6 negated on 2027-06-15. FA-0001: cost 3,600.00, depreciation 200.00, depreciated through 2027-03-31, `active` |
| FA119 | FA110 | Acquire FA-0001 2027-07-01; write down FA-0001 | `fixed-asset.disposed` (`assetNo`, args `document` FP-6) each time |
| FA120 | FA110 | Reverse FP-6 twice | The second: `fixed-asset.posting-already-reversed` |
| FA121 | Givens, DEP-1, DEP-2 | Simulate FA110 | The movements, the entry with the loss 200.00 and the number preview FP-6; nothing written |

## 8. Write-downs and changes of estimates (I8)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA130 | Givens, DEP-1, DEP-2 | `fixed-asset.write-down` FA-0003, 2027-03-31, 1,213.33, reason "Damaged" | FP-6. Movement: write-down +1,213.33. Entry FP-6, kind `fixed-assets.write-down`: 4310 +1,213.33 [FA-0003], 1790 −1,213.33 [FA-0003]. Book value 10,000.00. The run through 2027-04-30 gives FA-0003 333.33 |
| FA131 | Givens, DEP-1, DEP-2 | Write down FA-0003 dated 2027-04-30 (April not depreciated) | `fixed-asset.depreciation-due` (`postingDate`, args `through` 2027-04-30, suggestion `depreciation.post`) |
| FA132 | Givens, DEP-1, DEP-2 | Write down 11,213.34; 0.00; by BOT; without reason; dated 2027-03-15 after DEP-2 | `fixed-asset.write-down-exceeds-book-value` (args `bookValue` 11213.33); `fixed-asset.amount-invalid`; `fixed-assets.person-only`; `kernel.reason-required`; `fixed-asset.backdated` (args `lastDate` 2027-03-31) |
| FA133 | FA130 and the April run | `fixed-asset.write-back` FA-0003, 2027-04-30, 500.00, reason "Repaired" | Entry kind `fixed-assets.write-back`: 1790 +500.00 [FA-0003], 4310 −500.00 [FA-0003]. Net write-downs 713.33, book value 10,166.67. The May run gives 338.89 |
| FA134 | FA130 and the April run | Write back 1,213.34 | `fixed-asset.write-back-exceeds-write-downs` (args `writeDowns` 1213.33) |
| FA135 | Givens, DEP-1, DEP-2 | Write down FA-0003 2027-03-31 by 9,713.33; runs through April and May; write back 1,000.00 on 2027-06-15; run through June | Book value 1,500.00, below residual value 2,000.00: FA-0003 is not due through April or May and stays depreciated through March (RTJ 5 p27). The write-back is allowed (nothing due) and makes it 2,500.00. The June run gives FA-0003 83.33 (2,500.00 × 40 ÷ 1200) for June; April and May give 0.00 on their own basis (decision 13) |
| FA136 | FA130 | Reverse FP-6; then write down again (FP-7), run through April (DEP-3) and reverse FP-7 | The write-down is undone (book value 11,213.33). Then: `fixed-asset.later-postings` (args `asset` FA-0003, `kind` `depreciation`, `document` DEP-3) |
| FA137 | Givens, DEP-1, DEP-2 | `fixed-asset.change-terms` FA-0001, effective 2027-04-01, life 19, reason "Will be replaced in 2028" | Record version with life 19; `fixed-assets.terms-changed` (book ACCOUNTING, effective 2027-04-01). The April run gives 200.00 (3,400.00 ÷ (19 − 2)) |
| FA138 | Givens, DEP-1, DEP-2 | Change FA-0002 residual to 100.00 from 2027-04-01 | The April run gives 24.84 ((944.44 − 100.00) ÷ 34) |
| FA139 | Givens, DEP-1, DEP-2 | Change FA-0001 to declining balance 40 % from 2027-04-01 | The April run gives 113.33 (3,400.00 × 40 ÷ 1200 beats 100.00) |
| FA140 | Givens, DEP-1, DEP-2 | Change FA-0004 (never depreciated); FA-0001 effective 2027-03-01; effective 2027-04-15; effective 2027-06-01; the same terms; by BOT; without reason | `fixed-asset.terms-not-started` (suggestion `fixed-asset.update`); `fixed-asset.effective-before-depreciated` (args `depreciatedThrough` 2027-03-31); `fixed-asset.effective-not-month-start`; `fixed-asset.depreciation-due` (args `through` 2027-05-31); `fixed-asset.terms-unchanged`; `fixed-assets.person-only`; `kernel.reason-required` |
| FA141 | FA137 | Reverse DEP-2 | `depreciation.later-postings` (args `asset` FA-0001, `kind` `terms-change`) |
| FA142 | Givens, DEP-1, DEP-2 | Simulate FA130 and FA137 | The same events, entry and record version; nothing written |
| FA143 | FA135's write-down of FA-0003 (book value 1,500.00), the April and May runs, April and May closed | Change FA-0003's residual value to 1,000.00 effective 2027-04-01; then effective 2027-06-01; then run through June | `period.closed` (`effectiveFrom`). Then it commits: nothing was due in April or May, and depreciated-through moves to 2027-05-31 (decision 14). The June run gives FA-0003 50.00 (1,500.00 × 40 ÷ 1200; the straight-line floor is 500.00 ÷ 56 = 8.93) |

## 9. Assets on purchase invoices (I9)

Extra givens: vendor V1 (EUR, payables 2100); tax category STD (normal, 24 %, deductible account 1310); A7 FA-0007
*Laptop 2*, MACHINES, no in-service date.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA150 | Extra givens | `purchase.post-invoice` V1, 2027-02-10: line 1 "Laptop 2" 1 × 1,200.00, `fixedAsset` FA-0007, STD; line 2 "Paper" 1 × 100.00, account 4000, STD | PI-1. Posted line 1: account 1700, `fixedAsset` FA-0007. Entry PI-1: 2100 −1,612.00 (V1), 1700 +1,200.00 [FA-0007] (`PI-1 FA-0007 Laptop 2`), 4000 +100.00, 1310 +288.00, 1310 +24.00. FA-0007 movement 1: acquisition 1,200.00, document `purchase-invoice` PI-1, start 2027-03-01 |
| FA151 | FA150 | Read the tax lines and tax return lines | Two tax lines: STD 24 %, base 1,200.00, tax 288.00, `capitalGoods` true; STD 24 %, base 100.00, tax 24.00, `capitalGoods` false. A test return box with rule `(purchase, tax, [normal, reverse-charge], capitalGoods: true)` gives 288.00 for February |
| FA152 | Extra givens | Line with `fixedAsset` and account 4000; with `fixedAsset` and `receiptNo`; `fixedAsset` FA-0099; FA-0001 disposed; a host without the fixed-assets module | `purchase.asset-line-account` (`lines[0].account`); `purchase.asset-line-receipt` (`lines[0].receiptNo`); `fixed-asset.not-found` (`lines[0].fixedAsset`); `fixed-asset.disposed` (`lines[0].fixedAsset`); `purchase.asset-lines-unavailable` (`lines[0].fixedAsset`) |
| FA153 | FA150 | `purchase.post-credit-memo` of PI-1, 2027-03-20, reason "Returned" | PC-1. FA-0007 movement 2: credit, cost −1,200.00, document `purchase-credit-memo` PC-1. Entry PC-1: 2100 +1,612.00, 1700 −1,200.00 [FA-0007], 4000 −100.00, 1310 −288.00, 1310 −24.00. FA-0007 is `planned` |
| FA154 | FA150 and the run through 2027-03-31 (FA-0007 33.33) | FA153 | `fixed-asset.cost-below-depreciation` (`invoiceNo`, args `asset` FA-0007, `cost` 0.00, `depreciation` 33.33, suggestion `depreciation.reverse`) |
| FA155 | FA154's givens | `purchase.post-standalone-credit-memo` V1, 2027-04-20, line "Discount" 1 × 120.00, `fixedAsset` FA-0007, STD | PC-1: 2100 +148.80, 1700 −120.00 [FA-0007], 1310 −28.80 (capital goods). FA-0007 movement: credit −120.00; cost 1,080.00. The April run gives 29.90 ((1,080.00 − 33.33) ÷ 35) |
| FA156 | FA155 | `purchase.reverse-credit-memo` PC-1 | FA-0007 movement reversing the credit (+120.00); cost 1,200.00 |
| FA157 | FA153 | `purchase.reverse-credit-memo` PC-1 | The credit movement is reversed: cost 1,200.00, `active` |
| FA158 | Extra givens; V2 in USD | PI-2 of V2 with an asset line of 1,000.00 USD whose accounting amount is 800.00 | FA-0007 cost 800.00: the asset's values are in the accounting currency |
| FA159 | Extra givens | Two asset lines on PI-1 for FA-0007 and FA-0008, both MACHINES | Two journal lines on 1700, one per asset, never grouped |
| FA160 | Extra givens | Simulate FA150 | The purchase events, the FA-0007 movement (the contributor's) and the entry; nothing written |

## 10. Memo books (I13, deferred per Q2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA170 | Givens | `depreciation-book.set` TAX "Tax book"; then `ACCOUNTING` | Record `depreciation-book/C:TAX`. Then `depreciation-book.code-reserved` (`code`) |
| FA171 | FA170 | `fixed-asset.set-book-terms` FA-0001 in TAX: declining 20 %, 60 months, accumulated 0.00, depreciated through none | FA-0001 is in two books; TAX starts with cost 3,600.00 (an `opening` movement in TAX only, no entry) |
| FA172 | FA171 | `depreciation.post` through 2027-02-28 book TAX | DEP-n for TAX: FA-0001 max(3,600.00 × 20 ÷ 1200 = 60.00, 3,600.00 ÷ 60 = 60.00) = 60.00. No entry |
| FA173 | FA171 | Dispose FA-0001 | Both books derecognise; each catches up with its own terms; only `ACCOUNTING` posts |
| FA174 | FA171 | Write down FA-0001 in TAX by 500.00 | A TAX movement only; no entry |
| FA175 | FA171, no TAX run | `period.close` February after the `ACCOUNTING` run | Closes: memo books never block |
| FA176 | FA171 | `depreciation.post` book XYZ | `depreciation-book.not-found` (`book`) |

## 11. Reads and reconciliation (I12)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FA180 | Givens, DEP-1, DEP-2 | `fixed-assets.register` as of 2027-03-31 | FA-0001 3,600.00 / 200.00 / 0.00 / 3,400.00; FA-0002 1,000.00 / 55.56 / 0.00 / 944.44; FA-0003 12,000.00 / 786.67 / 0.00 / 11,213.33; FA-0004 50,000.00 / 0 / 0 / 50,000.00; FA-0005 2,400.00 / 100.00 / 0 / 2,300.00. MACHINES totals 16,600.00 / 1,042.23 / 15,557.77 |
| FA181 | FA180 | Register as of 2027-02-28 | FA-0005 not yet acquired is left out; FA-0001 depreciation 100.00 |
| FA182 | Givens, DEP-1, DEP-2, FA110 | `fixed-assets.roll-forward` 2027-01-01 to 2027-06-30, class MACHINES | Cost: opening 0, acquisitions 16,600.00, disposals −3,600.00, closing 13,000.00. Accumulated: opening 0, depreciation 1,242.23 (DEP-1 527.78 + DEP-2 514.45 + FP-6 200.00), disposals −400.00, closing 842.23. Book value closing 12,157.77 |
| FA183 | FA43 | Roll-forward 2027-01-01 to 2027-01-31, MACHINES | Column *brought forward*: cost 30,000.00, accumulated 12,000.00 |
| FA184 | FA12's journal, FA1 (no opening yet) | `fixed-assets.reconciliation` as of 2027-01-31 | 1700: register 0.00, referenced 0.00, unreferenced 30,000.00, difference 0.00, warning; 1790 likewise with −12,000.00 |
| FA185 | Givens, DEP-1, DEP-2 | Reconciliation as of 2027-03-31 | 1700: register 16,600.00 = referenced 16,600.00; 1790: −1,042.23 = −1,042.23 (MACHINES and LAND); 1890: −100.00; differences 0.00 |
| FA186 | Givens, DEP-1, DEP-2 | `fixed-asset.movements` FA-0001 | Three rows newest first: DEP-2 depreciation 100.00 (book value 3,400.00), DEP-1 100.00 (3,500.00), FP-1 acquisition 3,600.00 (3,600.00), each with a link to its document |
| FA187 | Givens, DEP-1, DEP-2 | `fixed-asset.list` filter status `active` | FA-0001 to FA-0005, with book values as FA180 |
| FA188 | Givens, DEP-1, DEP-2 | `depreciation.list`; the DEP-2 record | DEP-2, DEP-1; DEP-2 with four lines, total 614.45, the entry link, *Reverse* offered to ANNA |
| FA189 | Givens | Explain 4300's February balance after DEP-1 | By cost object: FA-0001 100.00, FA-0002 27.78, FA-0003 400.00; by DEPT: OPS 100.00, none 427.78 |
| FA190 | Any | Each list with 51 rows | Pages of 50 with a cursor; O(page) reads |

## 12. Contracts and country neutrality

- Every command and read appears in the generated contracts, REST and MCP (#578); schemas
  `fixed-assets.depreciation-start-request`/`-result` and `fixed-assets.depreciation-request`/`-result`; the System
  page's *Decision rules* lists both rules.
- `CountryNeutralityTests` passes: the module names no country, authority or format.

## 13. Estonia (I10, `Localization.EE`)

**Pack version 23** adds, in the order below; steps that need the module are gated by `fixed-assets.registered`:
- accounts 1800 *Immateriaalne põhivara* and 1890 *Immateriaalse põhivara akumuleeritud kulum* (asset, no direct
  posting); 3110 *Kasum põhivara võõrandamisest* (income; in `OTHER_INCOME` by the range 3100..3499); 4610 *Kahjum
  põhivara võõrandamisest* (expense; in `OTHER_EXPENSES` by 4600..4799). These are Additive;
- 1700 and 1790 created with direct posting off for a new company; for an existing company the Modifying steps
  `account-update:1700:no-direct-posting` and `account-update:1790:no-direct-posting`, guarded as inventory's 1500 step
  (the account exists, is not blocked, still allows direct posting, has the pack's name and category, and has no use in
  `account.uses`). An automatic update holds them until a person applies the update (auto-pack-updates);
- classes (Additive; each runs only when its cost and accumulated accounts are pack-shaped: created now, turned off by
  the step above, or already with the pack's name and category, not blocked, no direct posting and no other use):

| Class | Name | Cost / accumulated | Expense / gains / losses | Method |
| --- | --- | --- | --- | --- |
| `LAND` | Maa | 1700 / 1790 | 4300 / 3110 / 4610 | none |
| `BUILDINGS` | Ehitised | 1700 / 1790 | 4300 / 3110 / 4610 | straight line, no default life |
| `MACHINERY` | Masinad ja seadmed | 1700 / 1790 | 4300 / 3110 / 4610 | straight line, no default life |
| `OTHER` | Muu materiaalne põhivara | 1700 / 1790 | 4300 / 3110 / 4610 | straight line, no default life |
| `INTANGIBLE` | Immateriaalne põhivara | 1800 / 1890 | 4300 / 3110 / 4610 | straight line, no default life |

  A class step that does not run shows on the setup page as the warning `fixed-asset-class.setup-not-applied` (args
  `class`, `account`), as inventory's `inventory.setup-not-applied`;
- series `FA` (`FA-`, width 4), `FP` (`FP-`), `DEP` (`DEP-`);
- **KMD box 5.2** becomes a lines box: `TaxReturnLineRule(Purchase, Tax, [Normal, ReverseCharge], CapitalGoods: true)`
  in every KMD definition the pack ships. Box 5 is unchanged and still contains it. The XML element `fixedAssetsVat`
  carries the amount. The form instructions say: "Lahtris 5.2 märgitakse lahtri 5 summas sisalduv ettevõtluse tarbeks
  soetatud põhivara sisendkäibemaks" (2025–2026 form and the 2027 data composition alike; sources below);
- `EstonianSetup.Version`'s doc comment lists version 23's step keys, and the test helper
  `tests/NewDay.Localization.EE.Tests/PackHistory/EstonianPackHistory.cs` learns "before v23, `account:1700` and
  `account:1790` are created with direct posting" (as it has for 1500 before v12), so update tests can start at v22.

No default useful lives (decision 22); write-downs post to 4300 (the class has no write-down account), which is the
annual report's `DEPRECIATION` line *Põhivarade kulum ja väärtuse langus*. No tax book (decision 16).

| # | Given | When | Then |
| --- | --- | --- | --- |
| FAE1 | A new company, country EE | Apply the pack | 1700, 1790, 1800, 1890 without direct posting; 3110 and 4610; the five classes; series `FA`, `FP`, `DEP`. `account.uses` lists 1700, 1800 (`fixed-asset-cost`) and 1790, 1890 (`fixed-asset-depreciation`) |
| FAE2 | A company at version 22 with a journal 1700 +30,000.00 / 1790 −12,000.00 / 2900 −18,000.00 and the recurring journal `DEPR` on 4300 / 1790 | The pack update worker runs | Additive steps apply: 1800, 1890, 3110, 4610, `INTANGIBLE`, the series. The 1700 and 1790 updates and the four tangible classes wait; the System modules page says *Needs confirmation*. `DEPR` still posts |
| FAE3 | FAE2 | A person applies the update (`countrypack.apply`) | 1700 and 1790 lose direct posting; the four classes are set and show `fixed-asset-class.unreferenced-balance` (30,000.00; −12,000.00). The next `journal.post-recurring` `DEPR` is refused `account.no-direct-posting` (1790) |
| FAE4 | FAE3; FA-0001 in MACHINERY, 60 months, start 2025-01-01 | Opening acquisition 2027-01-01, cost 30,000.00, accumulated 12,000.00 | The legacy balances become FA-0001's; the warnings are gone; the January run gives 500.00 |
| FAE5 | FAE2 with 1700 renamed "Seadmed" by the tenant | The person applies the update | The 1700 step is skipped; LAND, BUILDINGS, MACHINERY and OTHER are not set; each shows `fixed-asset-class.setup-not-applied` (args `account` 1700). The company sets its classes by hand |
| FAE6 | A new EE company; February 2027: PI-1 as FA150 (category `STANDARD` 24 %; laptop 1,200.00 on an asset, paper 100.00 on 4000) | The KMD return for February | Box 5 312.00; box 5.2 288.00; XML `fixedAssetsVat` 288.00 |
| FAE7 | FAE6 and PC-1 (FA153) in March | KMD for March | Box 5 −312.00; box 5.2 −288.00 |
| FAE8 | FAE6 with an asset line whose tax is self-assessed (reverse charge, 1,000.00 at 24 %) | KMD for February | Box 5 includes the 240.00 input VAT and box 5.2 counts it too |
| FAE9 | A new EE company with FA110's postings | Annual report 2027, `EE-ANNUAL` | `PPE` = 1700 + 1790 net; `INTANGIBLES` = 1800 + 1890 net; `DEPRECIATION` includes 4300; `OTHER_INCOME` includes 3110; `OTHER_EXPENSES` includes 4610. The mapping lists 57 accounts |

## 14. Web (I12)

The generated module routes (`generated-module-routes.md`) give every list, record and thin form; the scenarios are
web unit tests and API tests.
- **Navigation.** *Finance* gains *Fixed assets*, *Depreciation runs* and *Fixed asset postings*; *Reports* gains
  *Fixed asset register*, *Fixed asset movements* and *Fixed asset reconciliation*; *Setup* gains *Asset classes* (and
  *Depreciation books* in I13).
- **The asset record**: header, terms and values per book, the warnings, related lists *Movements* (links to the
  documents) and *Schedule*, versions. Actions only as `GET /me/commands` permits (ui-permissions U66) and the state
  allows: *Acquire*, *Edit*, *Dispose*, *Write down* (not disposed); *Write back* (written down); *Change terms*
  (depreciation started); none when disposed (the disposal posting offers *Reverse*).
- **The run form** (`depreciation.post`): *Through date* with the last month end as placeholder, a class picker, an
  optional amounts grid; the live simulation panel lists each asset's months and amount and the total before *Post*
  (form-usability's simulation).
- **The disposal form** shows the catch-up, the book value and the gain or loss from the simulation before *Post*.
- **The class form**: account pickers filtered by category (filter-pickers), the warnings.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FAW1 | ANNA | Open the app | *Finance* shows *Fixed assets*, *Depreciation runs* and *Fixed asset postings*; *Reports* the three reports; *Setup* *Asset classes* |
| FAW2 | Givens | The asset list with filter class MACHINES, sorted by book value descending | FA-0003, FA-0001, FA-0002 |
| FAW3 | Givens, DEP-1, DEP-2; PIA, a person without `fixed-assets.post` | Open FA-0001 as ANNA; as PIA; FA-0004 after FA113 as ANNA | ANNA: *Acquire*, *Edit*, *Dispose*, *Write down*, *Change terms* (no *Write back*: nothing written down); PIA: none (`GET /me/commands`, ui-permissions U66); FA-0004: none, and its disposal posting offers *Reverse* |
| FAW4 | Givens without runs | Open the run form, enter 2027-02-28 | The simulation lists FA-0001 100.00, FA-0002 27.78, FA-0003 400.00 and the total 527.78 before *Post* |
| FAW5 | Givens, DEP-1, DEP-2 | The disposal form of FA-0001 with FA110's values | The simulation shows catch-up 200.00, book value 3,200.00, loss 200.00 |
| FAW6 | Language Estonian | Open FA-0001 | *Põhivara*, *Soetusmaksumus*, *Akumuleeritud kulum*, *Jääkmaksumus*, *Lõppväärtus*, *Kasulik eluiga* |
| FAW7 | Givens | FA-0002's *Schedule* | 36 rows as FA68 |
| FAW8 | Givens | Each action and read through MCP | The same tools and results as the forms |

## 15. Demo data (I11)

The demo scenarios stop posting to 1700 and 1790 (the pack protects them for new companies). Each scenario that has
assets gets a new version of the building blocks that hold them (demo-data.md decides the names):
- the opening balances leave out 1700 and 1790; each asset group becomes an asset with an acquisition against 2900 that
  brings its accumulated depreciation forward;
- the laptops a hire brings are purchase invoice lines naming a new asset;
- `DEPR` and its updates are gone; the month-end stage posts `depreciation.post` through the month end (the
  accountant), before the period close.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FAD1 | The trading company, the standard run | Run the scenario | No entry posts to 1700 or 1790 without a cost object; every month end has one `DEP` run; every month closes |
| FAD2 | The projects company, the standard run | Run the scenario | Each hire's laptop is an asset acquired by its purchase invoice; the reconciliation difference is 0.00 at every month end |
| FAD3 | Both | The verify checks | The demo-data checks pass; the `DEPR` counts in its tables become `DEP` runs |

## Invariants (property-tested)

The generator makes random sequences of class setup, asset creation, acquisitions (ordinary, opening, backdated),
purchase invoices and credit memos with asset lines, runs (with classes and explicit amounts), disposals, write-downs,
write-backs, changes of terms and reversals of random earlier documents, refused commands included, with dates moving
forward by up to two months.

| # | Invariant |
| --- | --- |
| FA200 | **The kernel harness holds**: every entry balances; simulate equals execute and writes nothing; a refused command changes nothing; replaying the events rebuilds identical states, rows, index entries and read models; retrying a committed command id is a duplicate |
| FA201 | **Book value**: per asset and book, book value = cost − depreciation − write-downs; cost, depreciation and write-downs are never negative; net write-downs never exceed what was written down |
| FA202 | **Depreciation never goes below residual value**: after a depreciation movement, book value ≥ min(residual value, the book value before it) |
| FA203 | **G/L = register**: per asset, the lines on its class's cost account with its cost object sum to its cost, and the lines on its accumulated account with its cost object sum to −(depreciation + write-downs); both are 0 once it is disposed. The reconciliation's difference is always 0.00 |
| FA204 | **Expense = movements**: in the `ACCOUNTING` book, every depreciation, write-down and write-back movement equals the line its document posted, on the movement's date, on the class's expense or write-down account with the asset as cost object |
| FA205 | **Run twice changes nothing**: after a run through E commits, another through E with the same filters is refused `depreciation.nothing-due` |
| FA206 | **Catch-up equals monthly**: when movements are entered in date order, one run through month M gives every asset the same per-month amounts as monthly runs through M |
| FA207 | **The life ends at residual value**: an asset with no write-down, no change of terms and no movement dated after the last month of its life has, once depreciated through that month, book value = residual value to the cent (straight line or declining balance) |
| FA208 | **Reverse is undo**: any document followed by its reversal restores every affected asset's values, depreciated-through and status, and every account balance, to the cent |
| FA209 | **Disposal**: after a disposal, cost, depreciation and write-downs are 0 in every book, and the gain minus the loss equals proceeds − the book value after catch-up |
| FA210 | **The blocker equals the run**: `period.close` of a month is refused with `depreciation.not-posted` exactly when `depreciation.post` through its last day would not be refused `depreciation.nothing-due` |
| FA211 | **Roll-forward**: for any dates and class, opening + movements = closing, for cost and for accumulated depreciation; the closing equals the register at the end date |
| FA212 | **Rows are written once**: no `fixed-asset-movement/…` row is ever rewritten; a month is depreciated at most once per asset and book (net of reversals) |
| FA213 | **Rules**: with no binding, each slot answers exactly its built-in rule, so the generated sequences give byte-identical events with and without the rule machinery |
| FA214 | **Purchasing**: an asset line's acquisition equals its journal line's amount; box 5.2 of any period equals the tax of capital-goods tax lines dated in it |

Each invariant comes with the first increment that can break it: FA200, FA201, FA203, FA208 and FA212 with I3 (FA208
grows with every reversal), FA213 with I4, FA202 and FA204–FA207 with I5, FA210 with I6, FA209 with I7, FA214 with I9,
FA211 with I12.

## Known limits

- Whole months only in the built-in rules; a part of the disposal month counts only if a bound rule says so.
- A run takes at most 500 due assets; larger companies run per class.
- The write-back cap of RTJ 5 p71 (the book value without the write-down) is not computed; the command caps at the net
  write-downs and the person checks the rest.
- The capital-goods VAT correction over 5 or 10 years (KMS §32(4)–(5)) is not computed; a company with partly exempt
  supplies corrects boxes 10 and 11 by hand. Box 5.2 counts only purchase lines that name an asset: VAT on an asset
  booked by a bank entry or a journal does not reach it.
- Box 5.2's rule goes into every KMD definition the pack ships. Periods before a company's first asset line have no
  capital-goods tax lines, so their returns (and the golden files of the KMD tests) do not change.
- A purchase credit memo is refused while it would take cost below the depreciation booked; the accountant reverses
  the run or posts the credit to another account.
- Values are in the accounting currency only.
- An asset created by mistake stays `planned`; there is no delete or block.
- Existing EE companies keep posting to 1700 and 1790 by journal until a person applies the held pack update; the
  update then stops their depreciation journals (FAE3).

## Not in this spec

- The revaluation model (Estonian GAAP allows only the cost model, RTJ 5 p83), units-of-production and other usage-based methods
  (a bound rule can compute them once usage data exists).
- Partial disposals, splitting and merging assets, transfers between classes, departments or companies; component
  accounting beyond separate assets (RTJ 5 p18).
- Disposing of an asset from a sales invoice line, acquiring from bank entries, e-invoice proposals or production
  (own work capitalised).
- Leases (RTJ 9, IFRS 16), investment property (RTJ 6), government grants reducing cost (RTJ 12), borrowing costs
  computed automatically.
- The capitalisation threshold (RTJ 5 p9) and an agent that proposes which purchase lines are assets.
- Numeric notes of the annual report (deferred by Villem, 14 Dec 2026) and the cash-flow statement; the roll-forward
  read gives their figures.
- Insurance, maintenance, locations, tags and labels; budgets and forecasts beyond the per-asset schedule.
- Approval policies on disposals.

## Errata to other specs

- **year-end-close.md** decision 19 and **slice-4/period-close.md** *Blockers in this increment*: depreciation adds
  the hard blocker `depreciation.not-posted` (this spec, *Period close*).
- **inventory.md**, *Protected accounts*: the list of providers gains Fixed assets (cost and accumulated depreciation
  accounts, no direct posting).
- **slice-2/purchases.md** and **standalone-credit-memos.md**: `PurchaseLine.fixedAsset`, asset lines not grouped,
  tax lines grouped also by capital goods, the slot `purchase.asset-line` and its errors.
- **slice-3/tax-returns.md**: `TaxReturnLine.capitalGoods` and the rule filter `capitalGoods`.
- **annual-report.md** EE16: the EE chart has 57 accounts at pack version 23 (adds 1800, 1890 `INTANGIBLES`; 3110
  `OTHER_INCOME`; 4610 `OTHER_EXPENSES`); in EE15 `PPE` and `INTANGIBLES` have no account that takes journals any
  more, so the test adds and maps one, as the scenario provides for such lines.
- **demo-data.md** line 675 ("A later scenario version uses the fixed-asset module"): done by I11 (section 15).

## Tests that change

- `tests/NewDay.Localization.EE.Tests/EstonianPackFingerprintTests.cs` and the pack tests: version 23 and its keys.
- The EE annual report tests of EE15 and EE16 (the account count).
- `tests/NewDay.Modules.TaxReturns.Tests/Estonia/KmdReturnTests.cs`: box 5.2 is no longer always 0.
- `tests/NewDay.DemoData.Tests`: the counts of `DEPR` postings become `DEP` runs.

## Labels (en / et)

| English | Estonian |
| --- | --- |
| Fixed asset | Põhivara |
| Asset class | Põhivara klass |
| Acquisition cost | Soetusmaksumus |
| Accumulated depreciation | Akumuleeritud kulum |
| Book value | Jääkmaksumus |
| Residual value | Lõppväärtus |
| Useful life (months) | Kasulik eluiga (kuud) |
| In-service date | Kasutuselevõtu kuupäev |
| Depreciation start | Amortiseerimise algus |
| Straight line / Declining balance / None | Lineaarne meetod / Kahaneva jäägi meetod / Ei amortiseerita |
| Depreciation run | Kulumi arvestus |
| Acquisition / Brought forward / Credit | Soetamine / Algsaldo / Kreeditarve |
| Disposal / Proceeds | Võõrandamine või mahakandmine / Müügitulu |
| Write-down / Write-back | Allahindlus / Allahindluse tühistamine |
| Change of estimate | Hinnangu muutus |
| Fixed asset register / movements / reconciliation | Põhivara register / liikumised / võrdlus pearaamatuga |
| Depreciation book | Amortisatsiooniraamat |

## Sources

| Rule | Source | Status |
| --- | --- | --- |
| Definitions (used over a year; residual value; depreciable amount; carrying amount); capitalisation threshold in the internal rules; cost; components; cost less depreciation and impairment; land not depreciated; methods; residual value stops and restarts depreciation; methods and rates in the internal rules; start when available for use, not suspended when idle; changes of estimates prospective (example 4); intangibles: straight line, up to 10 years, residual 0; impairment and its reversal cap; derecognition gain or loss; no revaluation model | RTJ 5 *Materiaalsed ja immateriaalsed põhivarad*, p6, p9, p11–12, p18, p21–22, p25, p27–30, p47–49, p50–52, p71–75, p76–78, p83: Minister of Finance regulation no. 105 (22.12.2017), annex 5, wording of 17.07.2026 no. 10, in force 1 Sep 2026 ([amending regulation](https://www.riigiteataja.ee/akt/124072026006), [annex 5, the text of RTJ 5](https://www.riigiteataja.ee/aktilisa/1240/7202/6006/RAM_m10_lisa5.pdf)) | Verified |
| The same principles under IFRS: review of life, residual value and method; start of depreciation; land; methods; derecognition; carrying amount; depreciation after impairment; reversal cap | IAS 16.30, 16.51, 16.54–16.55, 16.58, 16.61–16.62, 16.68, 16.71, 16.73(d); IAS 36.63, 36.117 ([IAS 16](https://www.ifrs.org/issued-standards/list-of-standards/ias-16-property-plant-and-equipment/), [IAS 36](https://www.ifrs.org/issued-standards/list-of-standards/ias-36-impairment-of-assets/)) | Cited (the full text needs a free IFRS account) |
| KMD box 5.2: the input VAT on fixed assets acquired for business, included in box 5 | Minister of Finance regulation no. 17 (10.06.2014) *Käibedeklaratsiooni vorm*, annex 1, wording of 06.11.2024 no. 22 ([annex 1](https://www.riigiteataja.ee/aktilisa/1121/1202/4005/RAM_m22_lisa1.pdf)); from 2027 regulation no. 19 (28.09.2026) *Käibedeklaratsiooni andmekoosseis*, annex 1 ([act](https://www.riigiteataja.ee/akt/102102026019), [annex 1](https://www.riigiteataja.ee/aktilisa/1021/0202/6019/RAM_28092026_m19_lisa1.pdf)) | Verified (both) |
| Input VAT on fixed assets is corrected over 10 calendar years (immovables) or 5 (other assets), from when the asset is entered in the books as a fixed asset in use; yearly; on disposal in the month of disposal | KMS §32(4), (4¹), (4²), (5) ([VAT Act](https://www.riigiteataja.ee/akt/130122025021), wording in force 1 Jan–30 Sep 2026) | Verified; check the current wording before building any correction |
| Capital goods and their adjustment period | Council Directive 2006/112/EC, Articles 187–189 ([EUR-Lex](https://eur-lex.europa.eu/eli/dir/2006/112/oj)) | Cited |
| Estonian companies pay income tax when profit is distributed, not when it is earned | [EMTA, tax liabilities of companies](https://emta.ee/en/business-client/registration-business/non-residents-e-residents/tax-liabilities-companies) | Verified |

## Questions for Villem

| # | Question | Recommendation |
| --- | --- | --- |
| Q1 | **What may agents do?** As specified, agents (and schedules) may create assets, post acquisitions, run monthly depreciation and dispose of assets; write-downs, write-backs and changes of useful life, residual value or method are person only with a reason; reversals need a reason. This is a trust-level choice. | As specified. Depreciation runs and acquisitions are routine and fully determined by the terms people set. If you want disposals person only too, it is one attribute and one scenario. |
| Q2 | **Memo books now or later?** #142's scope names depreciation books. No Estonian company needs a second book (no tax depreciation), and it is the most complex part. As specified, every contract already carries `book`, so adding memo books later changes no contract. | Build I1–I12 now and leave I13 (memo books) until a localization or a customer reporting to a group under other rules needs it. |
