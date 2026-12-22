# Partly deductible input VAT: VAT deductions per car, KMD rows 5.3 and 5.4 (issue #402)

**Goal.** A company records that only part of a purchase's input VAT may be deducted. In Estonia this is 50 % for a
passenger car that is also used privately (KMS § 30(3)). New Day then:

- posts the deductible part to input VAT and the rest to the line's own expense account;
- puts only the VAT deducted in box 5 of the VAT return;
- fills rows 5.3 and 5.4 with the VAT of the company's cars and the number of cars;
- lists the invoice in INF B with its full total, the VAT deducted and code 11.

Today a tax category deducts all of its VAT or none. A car lease can only be entered as a workaround: half the base
at STANDARD, the other half plus the VAT that may not be deducted on an EXEMPT line. The VAT comes out right, but the
VAT that is a cost hides inside a fake exempt base, row 5.4 and its count stay empty, and INF B has no code 11. Row
5.4 and its count have to be added by hand at the tax authority, so the file New Day records as filed is not the file
that was filed.

**The case.** A company leases a passenger car that its manager also drives privately. The lessor invoices
1,000.00 + 24 % VAT = 1,240.00 a month. Input VAT is 120.00; the cost is 1,120.00. KMD box 5 and row 5.4 carry
120.00 with one car. INF B lists the invoice with 1,240.00, VAT deducted 120.00 and code 11.

**Status.** Draft by the spec author, 22 Dec 2026; revised the same day after the `code-reviewer` review (no
blockers, five majors). Technical and design choices are decided here (*Decisions*; the orchestrator logs them on
#194). Of the two questions for Villem at the end, Q1 is decided (22 Dec 2026) and Q2 waits for
Villem. Not yet `villem-approved`.

**Issues.** #402, with its scope addition of 9 Dec 2026 (rows 5.3/5.4 and the car counts). Uses ADR 0041 (#549) and
`docs/specs/rule-bindings.md` for the rules, and `docs/specs/command-warnings.md` for the one new warning. Amends the
specs under *Approved specs that change*. Related: #142 (fixed assets: a car bought as an asset), #81 (the data-based
VAT return from 2027).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events,
journal lines (debit positive, in entry order, texts in `code` where they matter) or a typed error (`code`, field).
Amounts in EUR unless stated; a foreign amount is in brackets. Ids start at **DV1**. Every command scenario is also
simulated: the simulation returns exactly what execute writes, including warnings and the number preview, and writes
nothing (design rule 3).

## Sources

| # | Source | What it settles |
| --- | --- | --- |
| S1 | VAT Act (KMS), [RT I, 30.12.2025, 21](https://www.riigiteataja.ee/akt/130122025021), § 30 (the version from 1 Oct 2026 changed only § 39) | (3) 50 % of the input VAT on a passenger car used in business, bought or used under a usage contract (a lease), and on goods and services for it, is deducted. (4) No limit for a car bought for resale (p 1), for rental (p 2), mainly for paid passenger transport (p 3), mainly for driving lessons (p 4) or used only for business (p 5). (5) The pro rata of § 32 applies too. (6) The company informs the tax authority on the KMD form. The issue cites (4); the 50 % rule is (3) |
| S2 | KMS from 1 Jan 2027, [RT I, 30.12.2025, 22](https://www.riigiteataja.ee/akt/130122025022) | § 30(3)–(5) stay; (6) is repealed, but the 2027 return keeps rows 5.3/5.4 with the number of cars (S9) |
| S3 | Ministry of Finance, [KMS commentary, January 2026](https://www.fin.ee/sites/default/files/documents/2026-01/K%C3%A4ibemaksuseaduse%20kommentaarid%20jaanuar%202026.pdf), § 30 | 50 % whatever the actual private use. Car costs: fuel, spare parts, maintenance, repairs, parking, ferry tickets; not advertising on the car or a trailer. A body whose business is a smaller share of its activity deducts less (30 % business, 30 %). Row 5.3: cars under (4) p 3–5; row 5.4: cars used both in and outside business; each with the VAT deducted on them. Cars not actually used in the period (e.g. in repair) are declared too. Cars for resale or rental are not declared |
| S4 | EMTA, [VAT on passenger cars](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibemaksu-arvutamine-ja-tagastamine/soiduautodega-seotud-kaibemaksuarvestus) | The vehicles: M1 (including M1G), at most 3,500 kg, at most 8 seats besides the driver's. A sole trader with 40 % business use deducts 40 % |
| S5 | EMTA, [KMD form from 07.2025](https://emta.ee/sites/default/files/documents/2025-07/vorm_kmd_2025_07.pdf) | Box 5 is the total input VAT deductible by law, "including" rows 5.1–5.4: 5.3 the VAT on cars used wholly for business, 5.4 on cars used partly for business (the counts: S6, S7) |
| S6 | EMTA, [Rules of the system for VAT returns (KMD), 01.07.2025](https://ncfailid.emta.ee/s/aRrabiQRBASmB9d) | KMDP37/38: 5.3 or 5.4 filled while row 5 is empty is an error. KMDP39/40: 5.3 or 5.4 above 0 without a number of cars, or with 0, is an error. KMDP33–36: limited VAT payers may not fill them |
| S7 | EMTA, [vatdeclaration.xsd](https://ncfailid.emta.ee/s/W5ncAiYRyye2of3/download/vatdeclaration.xsd) (not committed: tax-returns open question 9) | Order `inputVatTotal`, `importVat`, `fixedAssetsVat`, `carsVat`, `numberOfCars`, `carsPartialVat`, `numberOfCarsPartial`, `euAcquisitionsGoodsAndServicesTotal`. The counts are `xs:integer`, 0 or more, at most 6 digits, optional |
| S8 | EMTA, [INF B instructions](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-b-osa-ostuarved-taitmise-juhised) | Column 6 is the invoice total with VAT, column 8 the VAT deducted in the period. Code 11 = partial deduction (§ 29(4), § 30 or § 32). Invoices with no right of deduction are not listed |
| S9 | Minister of Finance regulation, [KMD data composition from 2027](https://www.riigiteataja.ee/akt/102102026019), [annex 1](https://www.riigiteataja.ee/aktilisa/1021/0202/6019/RAM_28092026_m19_lisa1.pdf) | The 2027 return still has 5.3 and 5.4 with "Autode arv" |

## What exists today

- **Tax categories** (`src/NewDay.Modules.Finance/TaxSetup.cs`). A category has one treatment (`TaxTreatment`: normal,
  reverse charge, zero-rated, exempt, outside the scope), dated rates and one deductible account. A purchase at a
  normal or reverse-charged category deducts all of its tax; the others deduct none. Nothing in between, and nothing
  says which car a cost is for.
- **Tax engine** (`src/NewDay.Modules.Finance/TaxEngine.cs`). `TaxEngine.Calculate` (line 258) gives one line's tax,
  rounded half away from zero, and its postings: a purchase debits the category's deductible account with the whole
  tax; a reverse-charged one also credits the self-assessed account. Its slots `finance.tax-point`,
  `finance.tax-rate`, `finance.tax-reporting-date` and `finance.party-vat-treatment` (`TaxSlots`, lines 192–216) are
  chained and statutory, so no company can bind them (ADR 0041 item 4).
- **Decision rules.** `finance.due-date` (`src/NewDay.Modules.Finance/DueDates.cs`, declared with `.DecisionRule` in
  `FinanceModule.cs` lines 87–94) is the model: a request record with a contract name, a pure built-in rule, a check,
  a binding per company and a marker on the posted document.
- **Purchase posting** (`src/NewDay.Modules.Purchasing`). `PurchaseLine` (`PurchaseDocuments.cs`) is shared by
  `purchase.post-invoice` and `purchase.post-standalone-credit-memo`. `PurchaseInvoiceHandlers.Build` (line 730)
  posts the payables line first, then one expense line per (account, dimensions), then the receipt-matched lines,
  then per (category, rate, tax date) one deductible line and, for reverse charge, one self-assessed line. The
  posted tax line's comment says "All of it is deducted in this slice" (`PurchaseDocuments.cs` line 213).
  `purchase.post-credit-memo` (`PostCreditMemo`, line 222) copies the invoice's lines and rates. The standalone
  credit memo (`PurchaseStandaloneCreditMemoHandlers.cs`) computes its own; `purchase.reverse-credit-memo` negates it.
  `PurchasePostingLineExplainer` explains every entry line other than the payables line and the tax lines as an
  expense line (lines 64–69); `PurchaseTaxLineExplainer` finds a tax line by its entry index (line 32) and the
  document lines behind it by (category, rate, tax date) (lines 59–62).
- **Vendors** (`src/NewDay.Modules.Purchasing/Vendors.cs`). Nothing tax-related except the VAT treatment, which picks
  the tax category of a line without one (vat-from-item).
- **Bank postings** (`src/NewDay.Modules.Banking/BankPostings.cs`, `BankPostingHandlers.cs` line 234). A VAT-included
  line is split into net and tax by the same engine.
- **Tax returns core** (`src/NewDay.Modules.TaxReturns`). `TaxReturnLines.From` turns every posted tax line into a
  `TaxReturnLine` with its base and tax. Boxes select lines by direction, treatment, category, rate and party
  treatment and add up `Base` or `Tax` (`TaxReturnMeasure`). `TaxReturnLines.Booked` (`AddPurchase`,
  `TaxReturnModel.cs` line 298) books the whole tax on the deductible account; the settlement (`TaxSettlement.cs`)
  and the box 5 ↔ 1310 reconciliation compare that with the declared VAT. An annex row's VAT is the sum of its
  covered lines' `Tax`; its only code is the mixed-document code. A box has an amount, never a count.
- **KMD** (`src/NewDay.Localization.EE/EstonianVatReturn.cs`). Box 5 adds up the tax of normal and reverse-charged
  purchases. 5.1–5.4 are `Empty` (always 0.00). INF-B covers normal purchases with their whole tax and no code.
  `Kmd6Format.BodyElements` (line 221) has `carsVat` and `carsPartialVat` but not `numberOfCars` or
  `numberOfCarsPartial` (its comment, lines 215–220). KMD4 and KMD5 copy these boxes through `Earlier()` and share the
  body elements from box 3 on (`EstonianVatReturnHistory.cs`). `docs/design/estonian-compliance.md` plans the number
  of cars as a company setting; `docs/system/components/Localization.EE.md` lists 5.1–5.4 as "no rule".
- **Web.** The purchase invoice form (`PurchaseViews.cs`, view `purchase.invoice`) shows a defaulted tax category as
  the placeholder from the live simulation (`defaultFrom`). The VAT period page (`web/src/vatReturns/VatPeriodView.tsx`)
  shows box amounts only.

## Decisions

1. **A VAT deduction is a master record of its own, one per car.** It says how much of a line's input VAT may be
   deducted (a percentage), what kind of limit it is (its kind) and from when to when the car is in use. A purchase
   line names it. Rejected:
   - a share on the tax category (`STANDARD-50`): every category doubles per share, and it says nothing about which
     car, which the counts need;
   - a free percentage on the line: no car, no count, no default per car;
   - a vehicle register or the fixed-asset module (#142, release 2): too big, and a leased car is no asset;
   - a dimension value as the car: dimensions are the company's own analysis, carry no percentage, and a company may
     have none;
   - a typed number of cars per company (the design doc's "company setting"): it has to be kept in step by hand
     (Q1).
2. **Kinds are localization data.** The core knows a kind only as a code with labels, a default percentage and bounds,
   offered by the chained slot `finance.tax-deduction-kinds`. The Estonian pack offers `car-partial` (§ 30(3): default
   50, from 0 to 50, lower when business is under half of the activity, S3/S4) and `car-business` (§ 30(4) p 3–5: 100,
   fixed). A deduction without kind is allowed: a plain percentage, e.g. 0 % for entertainment (KMS § 30(1)). It
   counts in box 5 but in no row with a count. A car bought for resale or rental (§ 30(4) p 1–2) needs no deduction:
   its VAT is deducted in full and it is not declared in 5.3/5.4 (S3). No pack version change: kinds are code, not
   records the pack writes, so every Estonian company has them at once.
3. **The percentage is dated, like a tax rate, and passes a statutory slot.** A deduction keeps its percentages in a
   table by date. A line reads the row valid on the day its tax rate is read on: the tax point, or the rate date (a
   standalone credit memo's original invoice date, a bank posting's booking date). `finance.tax-deduction` starts from
   that percentage (100 without a deduction) and lets a localization refine it: the seam for the § 32 pro rata. It is
   chained and not bindable (tax is law, ADR 0041 item 4). Estonia registers nothing now.
4. **Which deduction a line has: the line, else a decision rule.** A line names a deduction, `NONE` (deduct all, ask
   nothing) or nothing. For nothing the decision rule `finance.tax-deduction-default` answers; its built-in rule is the
   vendor's `defaultTaxDeduction`, so a lessor's monthly invoice needs nothing set. It is asked only for lines whose
   treatment deducts tax and that post no receipt (decision 11). It never sees the line's text or amount (design
   rule 7). An outside system replaces it by naming the deduction (or `NONE`) on every line (ADR 0041 item 6).
5. **Posting.** Per line, D = T × p / 100, rounded to the currency's precision half away from zero (as the tax
   itself), and N = T − D. The deductible line carries D. N goes to the line's own account and dimensions, on a line
   of its own so it stays visible: VAT that cannot be deducted is part of the cost of what was bought (IAS 2.11,
   IAS 16.16(a)), so it follows the line. That is not a company choice, and there is no setting for it. A
   reverse-charged line still self-assesses all of T. Tax lines are grouped per (category, rate, tax date, deduction,
   percentage). In a foreign currency each group's tax converts as today (T_acc). D_acc is the conversion of the
   group's D, and N_acc = T_acc − D_acc is spread over the group's (account, dimensions) whose N is not 0: each gets
   the conversion of its N, and the one with the largest N (the first on a tie) takes the remainder. No 0.00 line is
   posted. The payables line never changes in the document currency. In the accounting currency it changes only when
   a deduction splits what was one tax group, by the rounding of converting each group's tax on its own (DV34a;
   `PurchaseInvoiceHandlers.cs` lines 792–797 and 836–848 convert per group and sum the entry).
6. **A credit memo of an invoice reverses what the invoice deducted**: it copies each posted line's deduction,
   percentage and deducted tax, and reads neither the record nor the slot. A standalone credit memo is computed like
   an invoice. Reversals negate.
7. **Tax returns get a measure, a filter, a count and a code.** Lines carry the deducted VAT and the deduction's code
   and kind. A new measure `Deducted` (the deducted VAT, or the tax when the line has no limit) feeds box 5. A rule may
   require deduction kinds. A box may also count deductions of given kinds. An annex row whose lines deduct less than
   their tax gets the annex's partial-deduction code; a document that deducts nothing is not listed (S8). The count
   belongs to the box and is not a box of its own, so the KMD keeps its 28 box codes (K45, VH11–VH13, VR10 hold).
8. **What is counted.** The deductions of the box's kinds that are in use on any day of the period, plus those of
   these kinds that a line of the period names. So a row with VAT always has a count (KMDP39/40), and a car in use
   without costs in the month is counted (S3: also a car in repair). Counts are informative: on their own they never
   make an amendment needed and never change the period's next step; an amendment made for another reason files the
   new counts (DV75, DV79).
9. **What the KMD file writes.** A count element right after its row's VAT element when the count is at least 1 and
   box 5 is not 0.00. A return with 5.3 or 5.4 not 0.00 while box 5 is 0.00 writes no file: EMTA refuses a filled
   5.3/5.4 without row 5 (KMDP37/38), so the format refuses it with a typed error
   (`localization.ee.kmd-cars-without-input-vat`), as it refuses a rate the version does not know, and the preview
   shows the refusal before filing (DV91).
10. **Outside its use dates a deduction is warned about, not refused** (`tax.deduction-not-in-use`, checked on the
    day the percentage is read on): a final invoice after a car is returned is normal. The line counts the car in its
    period.
11. **Lines that post a receipt take no deduction** (`purchase.deduction-on-receipt-line`): a line matched to a
    receipt, a return line or a landed-cost charge (`IsMatched || IsReturn || IsCharge`, `PurchaseInvoiceHandlers.cs`
    lines 415–427, 548, 551). Their amounts follow the received goods, so VAT not deducted on them would belong in the
    stock's cost, which `docs/specs/orders.md` leaves out.
12. **Privacy.** A deduction often names a car. Its code and name are company text whose hints say not to use a
    person's name; the name is marked `[UnattributedPersonalData]` in case someone types one anyway (as custom field
    values are). The tax returns' copy of the deductions keeps codes, kinds and dates only.

## Model

### Finance: VAT deductions

- **Record.** `TaxDeductionState(Code, Name, Kind?, Percents, InUseFrom, InUseUntil?, Version)` in the stream
  `FinanceStreams.TaxDeduction(company, code)` (category `finance.tax-deduction`, keyed like a tax category).
  `Percents` is a dated table like a tax category's rates: `TaxDeductionPercent(ValidFrom, Percent)` rows ordered by
  date. Its commands and events are `[AgentVisible(CompanyText)]`, as the tax category's are; the name is
  `[UnattributedPersonalData]` (decision 12).
- **`tax.create-deduction`** (`CreateTaxDeduction`):
  - `code`: a finance code (`^[A-Z0-9][A-Z0-9._-]{0,19}$`), not `NONE`;
  - `name`: required;
  - `kind`: optional, one the company's localization offers; it cannot change later;
  - `percent`: 0–100 with at most two decimals, within the kind's bounds; left out, the kind's default; required
    without a kind. It is the table's first row, valid from `inUseFrom`;
  - `inUseFrom`: required; `inUseUntil`: optional, not before `inUseFrom`.

  Event `tax.deduction-created` (`TaxDeductionCreated`, all fields).
- **`tax.set-deduction-percent`** (`SetTaxDeductionPercent`: `deduction`, `validFrom`, `percent`), the twin of
  `tax.set-rate`: adds a row to the table, or replaces the row valid from the same date. All three are required; the
  percentage is checked as on create.
  Event `tax.deduction-percent-set` (`TaxDeductionPercentSet(Deduction, Version, ValidFrom, Percent)`). A row equal to
  the one there saves nothing. Lines already posted keep the percentage they were posted with.
- **`tax.update-deduction`** (`UpdateTaxDeduction`): `code`; `name`, `inUseFrom` (null keeps); `inUseUntil`
  (`Optional<DateOnly?>?`: left out keeps, null clears). No `kind`: a car whose use changes gets a new record. Event
  `tax.deduction-updated` (`TaxDeductionUpdated`, the whole new version). A change that changes nothing saves
  nothing.
- **Which row a line reads.** The row valid on the day the line's tax rate is read on: `RateDate ?? tax point`
  (`TaxEngine.cs` line 272). Before the first row, the first row.
- **Reads.** `tax-deduction`: lookup whose first row is `NONE` ("No restriction: all VAT deducted"), then the
  deductions by code; the record page with its percentage table and versions. `tax-deduction.list`: grid with code,
  name, kind, latest percentage and the date it is valid from, in use from, in use until (in `SetupReads.cs`).
  `tax-deduction-kind`: lookup of the kinds the slot offers the company.
- **Scope.** The `setup` scope already covers `tax.*` (`src/NewDay.Host/Identity/ScopeCatalog.cs` line 248): no scope
  change.

### Finance: slots

| Slot | Kind | Request → result | Starts from | Check (else `kernel.rule-result-invalid`) |
| --- | --- | --- | --- | --- |
| `finance.tax-deduction-kinds` | chained, statutory | `TaxDeductionKindsRequest(Company, CompanyCountry)` → list of `TaxDeductionKind(Code, Labels, DefaultPercent, MinPercent, MaxPercent)` | empty list | codes `^[a-z0-9][a-z0-9-]{0,39}$` and unique; an `en` label; 0 ≤ min ≤ default ≤ max ≤ 100 |
| `finance.tax-deduction` | chained, statutory | `TaxDeductionRequest(Company, Category, Treatment, Direction, Date, TaxDeduction?, Kind?, Percent)` → `TaxDeductionAnswer(Percent)` | the request's percent: the record's row valid on `Date` (the day the rate is read on), or 100 without a deduction | 0–100, at most two decimals |
| `finance.tax-deduction-default` | **decision rule** (`.DecisionRule`, bindable) | `TaxDeductionDefaultRequest` (contract `finance.tax-deduction-default-request`: `Company`, `Command`, `Party?`, `PartyDefault?`, `LineNo`, `Account`, `Category`, `Treatment`, `ProductGroup?`, `Dimensions`; no description, no amount) → `TaxDeductionDefaultResult(TaxDeduction?)` (contract `finance.tax-deduction-default-result`) | built-in: `PartyDefault` (the vendor's default) | null, or a finance code other than `NONE`. A code with no record refuses the posting `tax.deduction-not-found` |

### Finance: tax engine and facts

- `TaxLineRequest` gains `TaxDeduction` (code or null) and `DeductionField` (its path for errors, e.g.
  `lines[0].taxDeduction`). The percentage is read on the day the rate is read on (decision 3).
- `TaxCalculation` gains `TaxDeduction`, `DeductionKind`, `DeductiblePercent` (100 when there is no limit),
  `DeductionValidFrom` (the row's date; null without a deduction), `Deducted` and `NonDeductible`. `Postings` carry
  the deductible part (and, for reverse charge, the whole self-assessed tax). `NonDeductible` is for the caller to
  post on the line's account. `TaxResult` gains `Warnings`.
- The slot is asked for every purchase line whose treatment deducts tax, so a later pro rata provider reaches lines
  without a deduction too.
- New explain facts (`TaxFacts`): `tax.deduction` (text), `tax.deduction-kind` (text), `tax.deductible-percent`
  (number), `tax.deduction-valid-from` (date), `tax.deducted` (amount), `tax.non-deductible` (amount),
  `tax.deduction-source` (`line`, `default`, `mixed`), `tax.deduction-rule` (text: `built-in` or the provider).

### Purchasing

- `PurchaseLine` gains `taxDeduction` (a code, `NONE` or null; `[Reference("tax-deduction")]`) on
  `purchase.post-invoice` and `purchase.post-standalone-credit-memo`. A line that posts a receipt refuses one
  (decision 11).
- `PostedPurchaseLine` gains `TaxDeduction`, `DeductiblePercent`, `DeductedTax` (document currency; null: all of the
  line's tax) and `TaxDeductionDefault`: the rule that gave the line its deduction, `built-in` (the vendor's default)
  or the bound provider's name; null when the line named its deduction or `NONE`, or the rule gave none. Unlike
  `DueDateRule` (null for the built-in rule), the built-in answer is marked too: otherwise a defaulted deduction looks
  typed.
- `PostedPurchaseTaxLine` gains `TaxDeduction`, `DeductionKind`, `DeductiblePercent`, `DeductionValidFrom`,
  `Deducted`, `DeductedAccounting` (null: all of `Amount` / `AmountAccounting`) and `NonDeductibleEntryLines` (the
  indices of the lines the non-deductible VAT posted to; null when none). `Amount` stays the whole tax. All of these
  are null on a document without a limit.
- **A group that deducts nothing** (ENT) keeps its `DeductibleAccount`; only its deductible entry line is left out.
  So the code that finds a line's tax line by category and rate, or reads the account, stays safe: the credit memo's
  copy (`PurchaseInvoiceHandlers.cs` line 305), the reversal's (`PurchaseStandaloneCreditMemoHandlers.cs`
  lines 283–284), `Booked` (`TaxReturnModel.cs` line 308) and the late lines (`TaxReturnLateLines.cs` line 74).
  Groups that differ only by deduction share the category, rate and tax date, and so the accounts, treatment and
  rate: whichever one a lookup finds answers alike. The deduction itself is read from the posted line.
- **JSON.** Every new nullable member of an event or a posted record is
  `[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]` (as on `Schedules.cs` line 257), so a
  document without a limit serializes byte for byte as today (invariant 3).
- **Journal.** Per tax group: the deductible line, the self-assessed line, then the non-deductible lines, one per
  (account, dimensions) of the group's lines whose share is not 0, in line order. The texts are today's
  `{no} {category name} {rate}%`, plus ` {deduction}` when the group has one. The deductible line keeps today's date
  (the tax date when it differs from the posting date); the non-deductible lines are costs and carry the posting date,
  as the expense lines do.
- **Explain.** `PurchaseTaxLineExplainer` also finds the tax line of a non-deductible line (line 32 also matches
  `NonDeductibleEntryLines`), matches the document lines behind it by deduction too (lines 59–62), and adds the
  deduction facts. `PurchasePostingLineExplainer` leaves the non-deductible lines out of its expense branch
  (lines 64–69), so they do not cite document lines as an expense line does; they keep its currency facts.
- `purchase.post-credit-memo` copies each invoice line's deduction, percentage and deducted tax (decision 6); the
  standalone credit memo computes like an invoice, reading percentages on its rate day (`originalInvoiceDate` when
  given). `purchase.reverse-credit-memo` rebuilds the credit memo's entry from its posted lines
  (`PurchaseStandaloneCreditMemoHandlers.cs` lines 276–290), so it copies their deductions the same way and negates
  the credit memo exactly, whatever the record says then (DV52).
- Views `purchase.invoice` and `purchase.standalone-credit-memo` get the hint `lines[].taxDeduction` →
  `defaultFrom` the simulated event's `lines[].taxDeduction`.
- **Vendors.** `vendor.create` gains `defaultTaxDeduction` (optional; must exist; not `NONE`); `vendor.update` gains
  it as `Optional<string?>?` (left out keeps, null clears); `VendorState.DefaultTaxDeduction`. Versioned like the rest
  of the vendor; `vendor.restore-version` restores it.

### Tax returns core

- `TaxReturnLine` gains `Deducted` (signed, accounting currency; null: `Tax`), `TaxDeduction` and `DeductionKind`.
  `TaxReturnLines.From` fills them from purchase invoices, both kinds of purchase credit memo and their reversals
  (bank postings in increment 10).
- `Booked` books `DeductedAccounting ?? AmountAccounting` on the deductible account, skipped when it is 0.00 (a
  booked amount is never 0, `TaxReturnModel.cs` line 147), and the whole tax on the self-assessed account as today, so
  a reverse-charged line that deducts nothing still books its self-assessed side (line 303 skips only a tax line whose
  whole tax is 0.00). Its count of the document lines behind a tax line also matches the deduction.
- `TaxReturnMeasure.Deducted`: a line's `Deducted ?? Tax`.
- `TaxReturnLineRule.DeductionKinds` (null: any line; else only lines whose deduction has one of these kinds).
- `TaxReturnBox.Count` (`TaxReturnCount(Kinds, Labels)`). `TaxReturnBoxValue` gains `Count` (int; null when the box
  has no count or counts nothing) and `Counted` (the codes counted, ordinal order; null when none), both left out of
  the JSON when null, so the stored returns of a company without deductions serialize as today.
  `TaxReturnBoxLayout` gains the count's labels.
- `TaxReturnAnnexDefinition.PartialDeductionCode`. A row gets it (after the mixed-document code) when one of its
  covered lines deducts other than its tax. For lines covered by a `Deducted` rule the row's VAT is the deducted VAT.
  A document whose covered lines all deduct 0.00 while one has tax is not listed and its net does not count toward the
  partner's threshold.
- **Deductions for counting.** A sync row `tax-returns.deductions/{company}` folds `tax.deduction-created` and
  `tax.deduction-updated` into `TaxReturnDeduction(Code, Kind, InUseFrom, InUseUntil)` items (no names, no
  percentages: `tax.deduction-percent-set` does not change it). Preview,
  filing and amendment read it (so it is in their read set) and pass it to `TaxReturnCalculator.Calculate`.
- `TaxReturnDifference` gains `Counts` (`TaxReturnCountChange(Code, Before, After)`); a missing count (a return filed
  before this change) compares as 0. A box amount change keeps the rule "change never 0".
- **Counts never make an amendment needed.** `NeedsAmendment` (`TaxReturnModel.cs` lines 860–864) stays boxes or
  annex rows. A difference in counts only is answered as no difference: `vat.amend-return` files nothing (no event,
  or `vat.amendment-not-needed` when late documents are listed; `TaxReturnHandlers.cs` line 340), and the preview's
  next step is unchanged (`TaxReturnPreviews.cs` lines 74–80). An amendment filed for another reason carries the new
  counts.

### KMD (Localization.EE)

- The pack answers `finance.tax-deduction-kinds` for a company in EE with `car-business` (100; 100–100) and
  `car-partial` (50; 0–50), labels in *Labels*.
- KMD6, and KMD4/KMD5 through `Earlier()`:
  - box 5: `(Purchase, Deducted, [Normal, ReverseCharge])`;
  - 5.3: `(Purchase, Deducted, [Normal, ReverseCharge], DeductionKinds [car-business])`, count of `car-business`;
  - 5.4: the same with `car-partial`;
  - INF-B: `(Purchase, Deducted, [Normal])`, `PartialDeductionCode` `11`.
- `Kmd6Format.BodyElements` gains `("5.3", "numberOfCars")` right after `("5.3", "carsVat")` and
  `("5.4", "numberOfCarsPartial")` right after `("5.4", "carsPartialVat")`. `KmdXml` writes these two from the box's
  count as an integer, when the count is at least 1 and box 5 is not 0.00. KMD4/KMD5 share them (they take KMD6's
  elements from box 3 on).
- **The format refuses cars without row 5.** `KmdXml.Write` writes no file when 5.3 or 5.4 is not 0.00 while box 5
  is 0.00: `localization.ee.kmd-cars-without-input-vat` (field `boxes`, rule `cars-need-input-vat`, args `box`,
  `amount`, `version`), as it refuses a rate the version does not know (`KmdRateNotInVersion`,
  `EstonianVatReturnHistory.cs` line 78). EMTA would refuse the file (KMDP37/38). The filing and the amendment are
  refused with it, and the preview lists it among the refusals the next command meets, before anything is filed.
- The local filing stand-in (`Check`) refuses, as EMTA does, a file with `carsVat` or `carsPartialVat` above 0
  without its count or with 0 (problem `cars-count`, KMDP39/40), and one with a cars or count element but no
  `inputVatTotal` (problem `cars-without-input-vat`, KMDP37/38).

### Banking (increment 10)

`BankEntryPostingLine` gains `taxDeduction`. `PostedBankEntryLine` gains `TaxDeduction` and `DeductedTax`;
`PostedBankEntryTaxLine` gains the same fields as the purchase tax line. The bank computes its own tax from the
VAT-included amount (`BankPostingHandlers.cs` lines 234–266), so it passes the deduction to the engine for the checks,
the slot and the warning, and applies the answer's `DeductiblePercent` to its own tax: D = round(tax × p / 100). A line
without a tax category that names a deduction is refused by the bank handler itself (`tax.deduction-not-applicable`),
as the engine is not asked for it. The default rule is asked with the vendor when `vendorId` is given (party null
otherwise). `bank-entry.reverse-posting` negates.

### Web

- **Settings → Tax → VAT deductions** (`tax-deduction.list`). *New* opens the generated `tax.create-deduction` form
  with the kind picker. Once a kind is picked, the percentage shows its default as the placeholder (from the simulated
  `tax.deduction-created`). The record page shows the percentage table and the versions, and offers *Change*
  (`tax.update-deduction`) and *Set percentage* (`tax.set-deduction-percent`).
- **Purchase invoice and standalone credit memo forms.** The lines get a *VAT deduction* column (picker, `NONE`
  first). An empty field shows the deduction the simulation chose as its placeholder. The preview's journal lines
  show the split.
- **Vendor.** *Default VAT deduction* on the forms and the record.
- **Posted purchase documents.** Per tax line: deduction, deductible %, deducted, not deducted; explain shows the
  new facts.
- **VAT period page.** A box with a count shows "Number of cars: n" under its amount as a whole number; explaining the
  count lists the counted deductions with links. INF B rows show their codes.
- **Bank posting dialog** (increment 10): a *VAT deduction* picker per line.

## Errors and warnings

| Code | Field | Rule | Args | Suggested next command |
| --- | --- | --- | --- | --- |
| `tax.deduction-code-invalid` | `code` | `code-format`, `code-not-reserved` | — | — (correct the field) |
| `tax.deduction-name-required` | `name` | `name-required` | — | — |
| `tax.deduction-duplicate` | `code` | `code-unique` | `code` | `tax.update-deduction` |
| `tax.deduction-not-found` | `code` (update), `deduction` (set percentage), `lines[i].taxDeduction` (postings), `defaultTaxDeduction` (vendor) | `deduction-exists` | `deduction` | `tax.create-deduction` |
| `tax.deduction-kind-unknown` | `kind` | `kind-offered` | `kind` | — |
| `tax.deduction-percent-invalid` | `percent` (create, set percentage) | `percent-required`, `percent-range`, `percent-within-kind` | `min`, `max`, `kind` (when one) | — |
| `tax.deduction-dates-invalid` | `inUseUntil` | `until-not-before-from` | — | — |
| `tax.deduction-not-applicable` | `lines[i].taxDeduction` | `deductible-tax-only` | `category` | — (remove it) |
| `purchase.deduction-on-receipt-line` | `lines[i].taxDeduction` | `not-on-receipt-line` | — | — |
| `localization.ee.kmd-cars-without-input-vat` | `boxes` | `cars-need-input-vat` | `box`, `amount`, `version` | — |
| `kernel.rule-result-invalid` | as the kernel gives it | the slot's check | `slot` | — |
| `kernel.rule-provider-missing` | as the kernel gives it | — | `slot` | `rule-binding.set` |
| `rule-binding.slot-not-bindable` | `slot` | `rule-declared` | — | — |
| warning `tax.deduction-not-in-use` | `lines[i].taxDeduction` | `in-use-on-line-date` | `deduction`, `date`, `from`, `until` (when one) | — |

Every new code has en/et `[Text]` and, where a next step exists, `[NextStep]` (*Labels*).

## Givens

Those of `docs/specs/standalone-credit-memos.md` (from `docs/specs/slice-2/purchases.md`): company "Demo OÜ", EUR, the
Estonian pack (bank 1020, input VAT 1310, the authority 1350, payables 2100, VAT payable 2410, self-assessed VAT 2411,
purchases 4000, other operating expenses 4100); STANDARD 24 % from 1 Jul 2025 (22 % before), RC-PURCHASE, EXEMPT;
vendor **V** "Kontoritarbed OÜ" (domestic, reg. 10000002); vendor **W** "Cloudware Ltd" (EU); USD at 0.8650 from 1 Nov
2026. New:

- vendor **L** "Initech Liising OÜ": domestic, posting group DOMESTIC, 14 days, reg. 10000008, no default deduction
  unless a scenario sets one;
- dimension **DEPT** with values SALES and ADMIN;
- deductions (DV1, DV2) **CAR-A** "Passenger car A" (`car-partial`, 50 %, in use from 2026-01-01), **CAR-B**
  "Passenger car B" (`car-business`, 100 %, from 2026-11-15) and **ENT** "Client entertainment" (no kind, 0 %, from
  2026-01-01).

Finance and Purchasing tests use a test provider of `finance.tax-deduction-kinds` that offers the Estonian pack's two
kinds under the same codes, so the figures match; the pack's own answer is DV80. November 2026 is open and not filed
unless a scenario says otherwise.

## 1. VAT deductions

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV1 | Givens without deductions | `tax.create-deduction` CAR-A "Passenger car A", kind `car-partial`, no percent, in use from 2026-01-01 | `tax.deduction-created` in CAR-A's stream: CAR-A, "Passenger car A", `car-partial`, percent 50 (the kind's default), from 2026-01-01, until null. Record `tax-deduction/CAR-A`: version 1 with those values, percentages [50 from 2026-01-01] |
| DV2 | DV1 | CAR-B "Passenger car B", `car-business`, no percent, from 2026-11-15; ENT "Client entertainment", no kind, percent 0, from 2026-01-01 | CAR-B with percent 100; ENT with kind null and percent 0 |
| DV3 | — | Errors, all at once where on one command: code empty, `car a`, 21 characters, `NONE`; blank name; kind `car-30`; no kind and no percent; percent 60 with `car-partial`; 50 with `car-business`; −1, 100.5 or 33.333; in use until 2025-12-31 with from 2026-01-01 | `tax.deduction-code-invalid` (`code`; rule `code-format`, for `NONE` `code-not-reserved`); `tax.deduction-name-required` (`name`); `tax.deduction-kind-unknown` (`kind`, args kind `car-30`); `tax.deduction-percent-invalid` (`percent`): `percent-required` (min 0, max 100), `percent-within-kind` (kind `car-partial`, min 0, max 50; kind `car-business`, min 100, max 100), `percent-range` (min 0, max 100); `tax.deduction-dates-invalid` (`inUseUntil`). Nothing written |
| DV4 | DV1 | `tax.create-deduction` CAR-A again | `tax.deduction-duplicate` (`code`) suggesting `tax.update-deduction` |
| DV5 | A company whose localization offers no kinds (core only, or a company in LV) | Create with kind `car-partial`; then without kind, percent 50 | `tax.deduction-kind-unknown`; the second is accepted (the core works without any localization) |
| DV6 | DV1 | `tax.set-deduction-percent` CAR-A 40 valid from 2026-11-25; the same again; 60 from 2026-12-01; 33.333 from 2026-12-01; CAR-X 40 from 2026-12-01 | `tax.deduction-percent-set` (CAR-A, version 2, 2026-11-25, 40): percentages [50 from 2026-01-01, 40 from 2026-11-25]. The repeat saves nothing (accepted, no event). 60: `tax.deduction-percent-invalid` (`percent`, rule `percent-within-kind`, args kind `car-partial`, min 0, max 50). 33.333: the same code, rule `percent-range`. CAR-X: `tax.deduction-not-found` (`deduction`) suggesting `tax.create-deduction`. Documents already posted keep their percentage |
| DV7 | DV1 | `tax.update-deduction` CAR-A `inUseUntil` 2026-12-31; the same again; `inUseUntil` given as null; `name` "Passenger car A, leased" with `inUseUntil` left out; CAR-X | `tax.deduction-updated` version 2, until 2026-12-31. The repeat saves nothing. Version 3, until cleared. Version 4 with the new name, until kept. CAR-X: `tax.deduction-not-found` (`code`, args deduction CAR-X) suggesting `tax.create-deduction` |
| DV8 | DV1, DV2 | Lookup `tax-deduction`; list `tax-deduction.list`; lookup `tax-deduction-kind` | Lookup: `NONE` "No restriction: all VAT deducted", then CAR-A, CAR-B, ENT. List rows with code, name, kind, latest percentage and the date it is valid from, in use from, in use until. Kinds: `car-business`, `car-partial` with labels, default, min and max. For a company whose localization offers none: no kinds |
| DV9 | A test provider of the kinds slot answering a kind with default 60 and max 50; or two kinds with one code; or min above max | Create a deduction of that kind | `kernel.rule-result-invalid` (slot `finance.tax-deduction-kinds`); nothing written |
| DV10 | — | An agent without the `setup` scope creates a deduction | Refused exactly as its `tax.create-category` is (`tax.*` is in the setup scope) |

## 2. Tax engine

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV20 | STANDARD 24 %, purchase, EUR | `TaxEngine.Calculate`, base 1,000.00, CAR-A | Tax 240.00, charged 240.00, deduction CAR-A, kind `car-partial`, percent 50, deducted 120.00, not deductible 120.00; postings 1310 +120.00. Without a deduction: as today (postings 1310 +240.00), percent 100, deducted 240.00, not deductible 0.00 |
| DV21 | RC-PURCHASE 24 % | Base 1,000.00, CAR-A | Tax 240.00, charged 0.00, deducted 120.00, not deductible 120.00; postings 1310 +120.00 and 2411 −240.00 |
| DV22 | STANDARD | Base 10.45, CAR-A; base −10.45 (a credit memo's line) | Tax 2.51 (2.508), deducted 1.26 (1.255, half away from zero), not deductible 1.25; mirrored −2.51, −1.26, −1.25 |
| DV23 | DV6; ENT; CAR-B | Base 1,000.00 each, tax point 25 Nov | CAR-A (40 %): 96.00 / 144.00. ENT: 0.00 / 240.00, no postings. CAR-B: 240.00 / 0.00, postings 1310 +240.00 |
| DV24 | — | Deduction CAR-X; CAR-A on an EXEMPT, zero-rated or outside-the-scope purchase line; CAR-A on a sales line; CAR-A with an unknown category | `tax.deduction-not-found` (the request's deduction field) suggesting `tax.create-deduction`; `tax.deduction-not-applicable` (rule `deductible-tax-only`, args category), also for the sales line; the unknown category refuses as today (`tax.category-not-found`) and the deduction is not checked |
| DV26 | Test providers of `finance.tax-deduction`: (a) 60 for CAR-A; (b) 80 for every purchase line; (c) 100.001, −1 or 33.333 | Base 1,000.00 | (a) deducted 144.00. (b) a line without a deduction deducts 192.00, deduction null, percent 80. (c) `kernel.rule-result-invalid` (slot `finance.tax-deduction`). With no provider (Estonia registers none): the record's percentage on the rate day, or 100 |
| DV27 | — | `rule-binding.set` on `finance.tax-deduction` or `finance.tax-deduction-kinds` | `rule-binding.slot-not-bindable` (`slot`): tax law is not a company's choice |
| DV28 | DV6 | Base 1,000.00 CAR-A with tax point 24 Nov; tax point 25 Nov; tax point 25 Nov with `RateDate` 10 Nov (a standalone credit memo's original invoice date); tax point 2025-12-31 | 50 % (deducted 120.00); 40 % (96.00); 50 % (120.00: read on the rate date, as the tax rate is); 50 % (before the first row, the first row; the line also gets `tax.deduction-not-in-use`). `DeductionValidFrom` 2026-01-01, 2026-11-25, 2026-01-01, 2026-01-01 |

## 3. Purchase invoices

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV30 | Givens | `purchase.post-invoice` L, `L-2026-11`, dated and posted 10 Nov: 1 × 1,000.00 "Car lease November" to 4100, STANDARD, `taxDeduction` CAR-A | PI-1: net 1,000.00, tax 240.00, total 1,240.00, total accounting 1,240.00. Line 1: charged tax 240.00, deduction CAR-A, percent 50, deducted tax 120.00, default marker null. One tax line: deductible entry line 2, STANDARD, normal, 24, valid from 1 Jul 2025, tax date 10 Nov, 1,000.00 / 240.00 (the same in accounting), 1310, deduction CAR-A, kind `car-partial`, percent 50 valid from 2026-01-01, deducted 120.00 (accounting 120.00), non-deductible entry lines [3]. Entry PI-1: 2100 −1,240.00 `PI-1` (party L); 4100 +1,000.00 `PI-1 Mitmesugused tegevuskulud`; 1310 +120.00 `PI-1 Standardmäär 24% CAR-A`; 4100 +120.00 `PI-1 Standardmäär 24% CAR-A`. Input VAT 120.00, cost 1,120.00, owed 1,240.00 |
| DV31 | Givens | L invoice: line 1 car lease 1,000.00 CAR-A, line 2 van lease 500.00 without deduction; both 4100 STANDARD | Net 1,500.00, tax 360.00, total 1,860.00. Tax lines: (STANDARD, 24, 10 Nov, CAR-A) 1,000.00 / 240.00, deducted 120.00; (STANDARD, 24, 10 Nov) 500.00 / 120.00, no deduction fields. Entry: 2100 −1,860.00; 4100 +1,500.00; 1310 +120.00 `PI-1 Standardmäär 24% CAR-A`; 4100 +120.00 `PI-1 Standardmäär 24% CAR-A`; 1310 +120.00 `PI-1 Standardmäär 24%` |
| DV32 | Givens | L invoice: 1,000.00 [DEPT SALES] and 200.00 [DEPT ADMIN], both 4100 STANDARD CAR-A | One tax line 1,200.00 / 288.00, deducted 144.00, deductible entry line 3, non-deductible entry lines [4, 5]. Entry: 2100 −1,488.00; 4100 +1,000.00 [SALES]; 4100 +200.00 [ADMIN]; 1310 +144.00; 4100 +120.00 [SALES]; 4100 +24.00 [ADMIN]. The VAT not deducted follows the line's account and dimensions |
| DV33 | Givens | L invoice in USD: 1 × 101.00 USD to 4100 STANDARD CAR-A | Tax 24.24 USD, deducted 12.12 USD. Entry: 2100 −108.34 (−125.24 USD); 4100 +87.37 (101.00 USD); 1310 +10.48 (12.12 USD); 4100 +10.49 (12.12 USD). Tax line: 101.00 / 24.24 USD, 87.37 / 20.97 EUR, deducted 12.12, deducted accounting 10.48. 10.48 + 10.49 = 20.97, the tax in EUR as today |
| DV34 | Givens | L invoice in USD: 50.50 USD [SALES] and 50.50 USD [ADMIN], 4100 STANDARD CAR-A | Each line: tax 12.12 USD, deducted 6.06, not deductible 6.06. Group: T_acc 20.97, D_acc 10.48, N_acc 10.49. SALES and ADMIN each convert 6.06 USD to 5.24; SALES, the largest share (the first on the tie), takes the 0.01 remainder. Entry: 2100 −108.33 (−125.24 USD); 4100 +43.68 [SALES]; 4100 +43.68 [ADMIN]; 1310 +10.48; 4100 +5.25 [SALES]; 4100 +5.24 [ADMIN]. One tax group either way, so the payables line is the one the same invoice posts without the deduction today |
| DV34a | Givens | L invoice in USD: line 1 50.50 USD to 4100 STANDARD CAR-A; line 2 50.50 USD to 4100 STANDARD without a deduction | Two tax groups, each 50.50 / 12.12 USD converting to 10.48. CAR-A deducts 6.06 USD (5.24); 5.24 is not deductible. Entry: 2100 −108.33 (−125.24 USD); 4100 +87.37 (101.00 USD); 1310 +5.24 (6.06 USD) `PI-1 Standardmäär 24% CAR-A`; 4100 +5.24 (6.06 USD) `PI-1 Standardmäär 24% CAR-A`; 1310 +10.48 (12.12 USD) `PI-1 Standardmäär 24%`. Without the deduction the same invoice has one group, 24.24 USD → 20.97: 2100 −108.34; 4100 +87.37; 1310 +20.97. The payables line is −125.24 USD both times; in EUR it is −108.33 instead of −108.34, the rounding of converting two groups instead of one (decision 5) |
| DV35 | Givens | `purchase.post-invoice` W, `IE-2026-11` dated 12 Nov: 1 × 1,000.00 "Fleet telematics, car A" to 4100, RC-PURCHASE, CAR-A | Net 1,000.00, tax 0.00, total 1,000.00; line self-assessed 240.00, deducted 120.00. Tax line: reverse charge, deductible entry line 2, reverse-charge entry line 3, non-deductible [4], deducted 120.00. Entry: 2100 −1,000.00 (party W); 4100 +1,000.00; 1310 +120.00; 2411 −240.00; 4100 +120.00. Self-assessed in full, half deducted, the other half a cost |
| DV36 | DV30 posted | V invoice `A-3001` dated 20 Nov: line 1 "Fuel, car B" 50.00 to 4100 STANDARD CAR-B; line 2 "Office paper" 200.00 to 4000 STANDARD | PI-2: net 250.00, tax 60.00, total 310.00. Entry: 2100 −310.00 (V); 4100 +50.00; 4000 +200.00; 1310 +12.00 `PI-2 Standardmäär 24% CAR-B`; 1310 +48.00 `PI-2 Standardmäär 24%`. The CAR-B tax line: deducted 12.00, percent 100, kind `car-business`, no non-deductible lines |
| DV37 | DV36 posted | V invoice `A-3002` dated 21 Nov: 1 × 900.00 "Client dinner" to 4100 STANDARD ENT | PI-3: total 1,116.00. Entry: 2100 −1,116.00; 4100 +900.00; 4100 +216.00 `PI-3 Standardmäär 24% ENT`. Tax line: deductible entry line null, deductible account 1310 kept, deducted 0.00, percent 0, kind null, non-deductible [2] |
| DV38 | Givens, with the orders module matching receipts; V's receipt R-1 and V's return RS-1 | A V invoice, errors all at once: line 1 names CAR-X; line 2 names CAR-A at EXEMPT; line 3 is matched to R-1 and names CAR-A; line 4 is a landed-cost charge on R-1 and names CAR-A. A V standalone credit memo whose line 1 credits RS-1 and names CAR-A | `tax.deduction-not-found` (`lines[0].taxDeduction`, args deduction CAR-X) suggesting `tax.create-deduction`; `tax.deduction-not-applicable` (`lines[1].taxDeduction`, args category EXEMPT); `purchase.deduction-on-receipt-line` (`lines[2].taxDeduction`, `lines[3].taxDeduction`). The credit memo: `purchase.deduction-on-receipt-line` (`lines[0].taxDeduction`). Nothing posted, no number drawn |
| DV39 | Givens (CAR-B from 15 Nov) | V invoice dated 10 Nov: 50.00 STANDARD CAR-B | Posted with CAR-B, accepted with the warning `tax.deduction-not-in-use` (`lines[0].taxDeduction`, args deduction CAR-B, date 2026-11-10, from 2026-11-15), kept with the commit (command-warnings) |
| DV40 | DV30 | Record `purchase-invoice/PI-1`; explain entry lines 2 (1310 +120.00), 3 (4100 +120.00) and 1 (4100 +1,000.00) | The record shows the line's deduction, percent and deducted tax, and the tax line's fields. Lines 2 and 3 explain alike (`PurchaseTaxLineExplainer`), in this order: `tax.category` STANDARD, `tax.treatment` normal, `tax.rate` 24, `tax.valid-from` 2025-07-01, `tax.date` 2026-11-10, `tax.base` 1000.00, `tax.category-source` line, `tax.deduction` CAR-A (source: CAR-A's record), `tax.deduction-kind` car-partial, `tax.deductible-percent` 50, `tax.deduction-valid-from` 2026-01-01, `tax.deducted` 120.00, `tax.non-deductible` 120.00, `tax.deduction-source` line. `PurchasePostingLineExplainer` gives line 3 no expense facts; line 1 cites the one document line 1000.00, as today |

## 4. Credit memos, reversals and corrections

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV50 | DV30; then DV6 (CAR-A at 40 % from 25 Nov) | `purchase.post-credit-memo` PI-1, posting and document date 2 Dec, vendor credit memo `L-K-1` | PC-1 copies PI-1's split: line deduction CAR-A, percent 50, deducted 120.00; tax line deducted 120.00 (credit memo amounts are positive), non-deductible [3], tax date 2 Dec. Entry PC-1: 2100 +1,240.00 (L); 4100 −1,000.00; 1310 −120.00 `PC-1 Standardmäär 24% CAR-A`; 4100 −120.00 `PC-1 Standardmäär 24% CAR-A`. The 40 % is not used: a credit memo reverses what its invoice deducted |
| DV51 | DV6 | `purchase.post-standalone-credit-memo` L, `L-K-7` dated 24 Nov: 1 × 100.00 to 4100 STANDARD CAR-A; instead dated 25 Nov; instead dated 25 Nov with `originalInvoiceDate` 2026-11-10 | 24 Nov (50 %): 2100 +124.00 (L), 4100 −100.00, 1310 −12.00, 4100 −12.00; tax line deducted 12.00, non-deductible [3]. 25 Nov (40 %): 1310 −9.60, 4100 −14.40. With the original invoice date: 50 %, read on the rate date as the tax rate is (1310 −12.00, 4100 −12.00) |
| DV52 | DV51's credit memo dated 24 Nov (50 %) committed | `purchase.reverse-credit-memo` of it, posted 30 Nov (CAR-A is 40 % from 25 Nov) | Its exact negation: 2100 −124.00, 4100 +100.00, 1310 +12.00, 4100 +12.00 |
| DV53 | L with default CAR-A (DV60) | Standalone credit memo line without a deduction | CAR-A, `taxDeductionDefault` `built-in`: the rule is asked as for an invoice |
| DV54 | An invoice posted before this change | Its credit memo | Byte-identical to today: no deduction fields, the same entry |
| DV55 | November open. The workaround PI-1: L `L-2026-W` dated and posted 5 Nov, 1 × 500.00 to 4100 STANDARD and 1 × 620.00 to 4100 EXEMPT; entry 2100 −1,240.00, 4100 +1,120.00, 1310 +120.00 | (1) `purchase.post-credit-memo` PI-1 posted 20 Nov, no document date and no vendor credit memo number, reason "Entered as a workaround before partial deduction existed"; (2) `purchase.mark-internal-correction` PC-1; (3) `purchase.post-invoice` L `L-2026-W` dated 5 Nov, posted 20 Nov, 1 × 1,000.00 to 4100 STANDARD CAR-A | PC-1: 2100 +1,240.00, 4100 −1,120.00, 1310 −120.00, tax date 20 Nov. PI-2: DV30's entry with PI-2's texts, tax date 5 Nov; the vendor's number is free again because PI-1 is credited. The ledger totals are unchanged (4100 +1,120.00, 1310 +120.00, 2100 −1,240.00); the VAT not deducted now has its own line. KMD November (increment 8a): 5 120.00 (120.00 − 120.00 + 120.00), 5.4 120.00, count 1 [CAR-A]. INF B leaves out the marked pair (annex-internal-pairs AP30) and lists PI-2: `L-2026-W`, 2026-11-05, 1240.00, 120.00, code 11. Without step 2: three rows (PI-1 1240.00 / 120.00; PC-1 −1240.00 / −120.00; PI-2 1240.00 / 120.00 / 11); L's net 1,120.00 − 1,120.00 + 1,000.00 = 1,000.00, still listed |
| DV56 | As DV55, but PI-1 dated and posted 5 Oct; October and November filed; December open, with V's office paper invoice (1 × 200.00 to 4000 STANDARD, dated 1 Dec) | (1) credit memo of PI-1 posted 3 Dec, no document date; (2) `L-2026-W` again, dated 5 Oct, posted 3 Dec, CAR-A | PC-1 tax date 3 Dec. PI-2's tax point 5 Oct is in filed October, so it is reported on 3 Dec (late purchase invoice, slice-3/tax-returns K27); no `vat.amendment-due` for October. KMD December (increment 8a): 5 48.00 (48.00 − 120.00 + 120.00); 5.4 120.00, count 1 [CAR-A]. October's car VAT shows in December's 5.4, above box 5: EMTA checks only that row 5 is filled (KMDP38); with nothing else in December box 5 would be 0.00 and the return refused (DV91). L's December net −1,120.00 + 1,000.00 = −120.00: L is not listed, marked or not (the pair's documents are in different periods, annex-internal-pairs AP33). Dating the credit memo 5 Oct instead amends October (box 5 −120.00) and still reports the new invoice in December (K27). Hence Q2: leave a filed month alone |

## 5. The default rule

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV60 | Givens | `vendor.update` L `defaultTaxDeduction` CAR-A; `vendor.create` X with CAR-X; `vendor.update` L with `NONE`; L with null | L's next version has default CAR-A (its history shows it). CAR-X and `NONE`: `tax.deduction-not-found` (`defaultTaxDeduction`) suggesting `tax.create-deduction` (`NONE` is no record). Null clears it |
| DV61 | L default CAR-A | L invoice line 1 × 1,000.00 to 4100 STANDARD, no `taxDeduction` | As DV30, with line deduction CAR-A and `taxDeductionDefault` `built-in`. The rule was asked once, with company, command `purchase.post-invoice`, party L, party default CAR-A, line 1, account 4100, category STANDARD, treatment normal, product group null and the line's dimensions; no description and no amount (design rule 7). Explain: `tax.deduction-source` default, `tax.deduction-rule` built-in |
| DV62 | DV61 | The same with `taxDeduction` `NONE` | No limit: 1310 +240.00 as today; the rule was not asked; no deduction fields |
| DV63 | DV61 | The same with `taxDeduction` CAR-B | CAR-B (100 %): 1310 +240.00 `PI-1 Standardmäär 24% CAR-B`; the rule was not asked |
| DV64 | DV61, with the orders module | A line at EXEMPT; a zero-rated line; a line matched to a receipt; a landed-cost charge line; a standalone credit memo's return line | The rule is not asked; no deduction; nothing refused |
| DV65 | A test module registers provider `fleet-by-account` on `finance.tax-deduction-default`: CAR-B for account 4100, else the previous answer; `rule-binding.set` binds it | V invoice (V has no default): a line to 4100 without a deduction; L invoice: a line to 4000 | V's line: CAR-B, marker `fleet-by-account`. L's line: CAR-A (the built-in answer passed on), marker `fleet-by-account` |
| DV66 | A provider answering `car a` or `NONE`; one answering CAR-X; a binding to a provider no longer installed | A line without a deduction | `kernel.rule-result-invalid` (slot `finance.tax-deduction-default`); `tax.deduction-not-found` (`lines[0].taxDeduction`, args deduction CAR-X); `kernel.rule-provider-missing`. Nothing posted |

## 6. Tax returns core

A test definition **TESTD**: box `IN` (purchase, Tax, normal and reverse charge), box `DED` (purchase, Deducted,
normal and reverse charge), box `CARS` (purchase, Deducted, normal and reverse charge, kinds [`car-partial`], count of
`car-partial` labelled "Number of cars" / "Autode arv"), annex `PUR` (purchase, Deducted, normal, threshold 1,000.00,
per document, partial deduction code `P`).

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV70 | DV30, DV35, DV37 | `TaxReturnLines.From` of their events; `Booked` | PI-1: one line, purchase-invoice PI-1, base 1,000.00, tax 240.00, deducted 120.00, deduction CAR-A, kind `car-partial`; booked 1310 +120.00. W's invoice: tax 240.00, deducted 120.00; booked 1310 +120.00, 2411 −240.00. PI-3 (ENT): deducted 0.00, nothing booked. W's invoice with ENT instead of CAR-A: booked 2411 −240.00 only. An event from before this change: deducted null, booked as today |
| DV71 | DV30, DV36, DV37 | TESTD November | `IN` 516.00 (240.00 + 60.00 + 216.00); `DED` 180.00 (120.00 + 60.00 + 0.00). A line without a deduction counts the same in both |
| DV72 | DV30, DV36 | TESTD November, box `CARS` | 120.00 (PI-1 only): the CAR-B and the unlimited lines are not of kind `car-partial` |
| DV73 | Deductions: CAR-A (from 2026-01-01), CAR-C (`car-partial`, from 2026-11-20), CAR-D (`car-partial`, 2026-01-01 to 2026-10-31), CAR-B (`car-business`); no November lines | TESTD November, then with a November line naming CAR-D (an invoice for October fuel, tax date 3 Nov); TESTD October | November: `CARS` 0.00, count 2, counted [CAR-A, CAR-C]; CAR-D ended in October, CAR-B is another kind. With the CAR-D line: count 3 [CAR-A, CAR-C, CAR-D]. October: count 2 [CAR-A, CAR-D]. A box without a count, or one that counts nothing, has count null |
| DV74 | DV30, DV31 (as PI-4), DV36, DV37 | TESTD November, annex `PUR` | L: PI-1 (total 1,240.00, VAT 120.00, codes [P]) and PI-4 (1,860.00, 240.00, [P]). V: PI-3 deducts nothing, so it is not listed and its 900.00 does not count; V's net is 250.00, below the threshold, so V is not listed. (Counting PI-3, V would reach 1,150.00 and be listed.) A document whose lines are all fully deducted gets no code |
| DV75 | TESTD November filed with DV30 only (`CARS` 120.00, count 1 [CAR-A]); then CAR-C created in use from 2026-11-20 | Preview TESTD November; `vat.amend-return` TESTD November; then L's standalone credit memo dated 28 Nov, posted 2 Dec, 1 × 100.00 to 4100 STANDARD CAR-A, and `vat.amend-return` again | Preview: `CARS` count 2 [CAR-A, CAR-C], next step None. The amend takes the not-needed path, as for no difference (`TaxReturnHandlers.cs` line 340, K25): no filing; nothing is written, as no late documents are listed (with late documents it would be `vat.amendment-not-needed`). The credit memo keeps its own date (K29) and raises `vat.amendment-due`: next step Amend, and the amendment's difference has `CARS` 120.00 → 108.00 (with `IN` and `DED`) and `Counts` [`CARS` 1 → 2] |
| DV76 | DV30 | `vat.file-return` TESTD November and `tax.update-deduction` CAR-A (`inUseUntil` 2026-10-31) commit concurrently | The deductions row is in the filing's read set: the filing that read the older row reruns and counts the committed state (as K30) |
| DV77 | Rows folded before this change; a company without deductions | Any return | `Deducted` reads as `Tax`; every amount, annex and file as today |
| DV78 | DV73 | TESTD November period layout and preview | Layout: `CARS` carries the count labels. Preview: `CARS` amount 0.00, sources none, count 2, counted [CAR-A, CAR-C] |
| DV79 | TESTD November filed before this change, so its `CARS` value has no count; CAR-A in use; nothing posted since | Preview TESTD November | `CARS` count 1 [CAR-A] against none (compared as 0); no box or annex row changed, so next step None |

## 7. KMD (Localization.EE)

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV80 | A company in EE; one in LV | `finance.tax-deduction-kinds` | EE: `car-business` (100; 100–100) and `car-partial` (50; 0–50) with the labels in *Labels*. LV: the EE provider adds nothing |
| DV81 | — | `KmdReturn.Definition`, `Kmd5Definition`, `Kmd4Definition`; `Kmd6Format.BodyElements` | Box codes unchanged (28, 27, 26: K45, VH11–VH13). Box 5: (purchase, Deducted, normal and reverse charge). 5.3: (purchase, Deducted, normal and reverse charge, kinds [`car-business`]) with a count of `car-business`, "Number of cars" / "Autode arv". 5.4: the same with `car-partial`. INF-B: (purchase, Deducted, normal), partial deduction code `11`. Every other box and annex unchanged. Body elements: `numberOfCars` right after `carsVat`, `numberOfCarsPartial` right after `carsPartialVat`; KMD4/KMD5 share them (VH14 holds) |
| DV82 | Givens; PI-1 (DV30), PI-2 (DV36), PI-3 (DV37); nothing else in November | `vat.file-return` KMD 2026-11-01, `manual` | 5 180.00 (PI-1 120.00, PI-2 60.00; PI-3 adds 0.00); 5.3 12.00 (PI-2), count 1 [CAR-B]; 5.4 120.00 (PI-1), count 1 [CAR-A]; 4 0.00; 12 0.00; 13 180.00; every other box 0.00. INF B: one row, L (10000008, "Initech Liising OÜ"), `L-2026-11`, 2026-11-10, total 1,240.00, VAT 120.00, codes [11]. V is not listed (PI-3 deducts nothing, so V's net is 250.00). Golden file `kmd/2026-11-cars.xml`: after the flags `noSales` true, `noPurchases` false, `sumPerPartnerSales` false, `sumPerPartnerPurchases` false, the body is `inputVatTotal` 180.00, `carsVat` 12.00, `numberOfCars` 1, `carsPartialVat` 120.00, `numberOfCarsPartial` 1. `purchasesAnnex`: one `purchaseLine` with `sellerRegCode` 10000008, `sellerName` Initech Liising OÜ, `invoiceNumber` L-2026-11, `invoiceDate` 2026-11-10, `invoiceSumVat` 1240.00, `vatInPeriod` 120.00, `comments` 11 |
| DV83 | DV82 | Its settlement | `vat.return-settled` payable −180.00: 1310 −180.00, 1350 +180.00 (a claim on the authority, as slice-4/vat-settlement V3). Reconciliation: box 5 180.00 = booked on 1310 (the 120.00 + 216.00 not deducted are on 4100). No `vat.settlement-difference` |
| DV84 | CAR-A only; W's `IE-2026-11` (DV35) alone in November | File KMD November | 1 1,000.00; 4 240.00; 5 120.00; 5.4 120.00, count 1 [CAR-A]; 6 1,000.00; 12 120.00; 13 0.00. No INF B row (reverse charge is not in INF B). Settled payable 120.00: 1310 −120.00, 2411 +240.00, 1350 −120.00 |
| DV85 | CAR-A and CAR-B in use; December's only purchase V's office paper 200.00 STANDARD; then a month with no purchases at all | File KMD December; then that month | December: 5 48.00; 5.3 0.00, count 1 [CAR-B]; 5.4 0.00, count 1 [CAR-A]. The file has `inputVatTotal` 48.00, `numberOfCars` 1, `numberOfCarsPartial` 1, and neither `carsVat` nor `carsPartialVat`: cars in use are declared even without costs (S3). The month without purchases: the return shows the counts; the file writes no count element (box 5 is 0.00, KMDP37/38) |
| DV86 | vat-returns-history's data (KMD from 2024); CAR-OLD (`car-partial`, from 2024-01-01); L invoice dated 10 Mar 2025, 1 × 1,000.00 STANDARD (22 %) CAR-OLD | File KMD March 2025 (KMD5) | Tax 220.00, deducted 110.00. 5 110.00; 5.4 110.00, count 1 [CAR-OLD]; 13 110.00. The file (`version` KMD5): `inputVatTotal` 110.00, `carsPartialVat` 110.00, `numberOfCarsPartial` 1 |
| DV87 | A company without deductions | Every existing KMD/INF golden file of the K-, VH- and VR- scenarios | Byte-identical. 5.3 and 5.4 are 0.00 with count null; no count element |
| DV88 | October filed | L `L-2026-10` dated 28 Oct, posted 3 Nov, 1,000.00 STANDARD CAR-A; file November | Reported on 3 Nov (K27): November 5.4 includes its 120.00 and counts CAR-A; INF B lists it with invoice date 2026-10-28 |
| DV89 | DV82's file; a hand-made file with `carsPartialVat` 120.00 and no `numberOfCarsPartial`; one with `numberOfCars` 1 and no `inputVatTotal` | The local filing stand-in; with `NEWDAY_KMD_XSD` set, the optional XSD test | DV82's file accepted. The others rejected with problems `cars-count` and `cars-without-input-vat`. The new golden file validates against the XSD |
| DV90 | DV82 filed | Credit memo of PI-1, posted 2 Dec, document date 30 Nov, `L-K-2`; then `vat.amend-return` KMD November | `vat.amendment-due` KMD November (the credit memo keeps its own date, K29). Difference: 5 180.00 → 60.00; 5.4 120.00 → 0.00; 13 180.00 → 60.00. Counts unchanged (CAR-A is still in use). INF B: PI-1's row is removed (L's net 1,000.00 − 1,000.00 = 0.00 is below the threshold) |
| DV91 | DV56, but December has no other purchase | Preview KMD December; `vat.file-return` KMD December | 5 0.00 (−120.00 + 120.00); 5.4 120.00, count 1 [CAR-A]. The preview lists the refusal; the filing is refused `localization.ee.kmd-cars-without-input-vat` (`boxes`, rule `cars-need-input-vat`, args box 5.4, amount 120.00, version KMD6) and writes no file. Another December purchase, or the correction moved to another month, lets it file (*Known limits*) |

## 8. Web

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV100 | Pack applied | Settings → Tax → *VAT deductions*; *New*; pick kind `car-partial`, in use from 2026-01-01; save without a percentage; on the record, *Set percentage* 40 from 2026-11-25 | The list with columns code, name, kind (label), latest percentage and its date, in use from, in use until. The form shows the kind's label in the picker and 50 as the percentage's placeholder (from the simulated event); saved with 50 from 2026-01-01. The record shows the table [50 from 2026-01-01, 40 from 2026-11-25] |
| DV101 | L with default CAR-A | New purchase invoice for L, a line 1,000.00 at 4100 with *VAT deduction* empty | The field shows CAR-A as its placeholder from the live simulation; the preview's journal lines show 1310 +120.00 and 4100 +120.00, both `PI-1 Standardmäär 24% CAR-A`. Picking `NONE` shows 1310 +240.00 |
| DV102 | Givens | Vendor form and record of L | *Default VAT deduction* (picker); after saving, the record shows CAR-A |
| DV103 | DV30 | Posted PI-1's page; explain the 1310 line | Its tax line shows deduction CAR-A, deductible 50 %, deducted 120.00, not deducted 120.00; explain lists the facts of DV40 with en/et texts |
| DV104 | DV82 | VAT period page KMD November | Rows 5.3 and 5.4 show 12.00 and 120.00 with "Number of cars: 1" / "Autode arv: 1" as whole numbers; explaining a count lists CAR-B (CAR-A) linking to its record; the INF B row shows code 11 |
| DV105 | — | Estonian UI | Every new label, hint, error, warning and fact has its Estonian text (the texts invariant) |
| DV106 | — | MCP tools and REST | `tax.create-deduction`, `tax.set-deduction-percent` and `tax.update-deduction` exist on both with the generated schemas; `purchase.post-invoice`, `purchase.post-standalone-credit-memo` and (increment 10) `bank-entry.post-to-account` have `lines[].taxDeduction`; `vendor.create`/`vendor.update` have `defaultTaxDeduction` (mcp-parity) |

## 9. Bank postings (increment 10)

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV110 | A statement line −62.00 (card fuel) | `bank-entry.post-to-account` [{ 4100, STANDARD, `taxDeduction` CAR-A, "Fuel car A" }] | BP-1: 1020 −62.00 `BP-1`; 4100 +50.00 `Fuel car A`; 1310 +6.00 `BP-1 Standardmäär 24% CAR-A`; 4100 +6.00 `BP-1 Standardmäär 24% CAR-A`. Tax line 50.00 / 12.00, deducted 6.00 (the engine's 50 % applied to the bank's own tax), CAR-A, `car-partial`, 50. `TaxReturnLines.From`: deducted 6.00; booked 1310 +6.00 |
| DV111 | L default CAR-A | The same line without a deduction, with `vendorId` L; without `vendorId` | With L: CAR-A, marker `built-in`. Without: the rule is asked with party null; the built-in answers none; 1310 +12.00 as today |
| DV112 | DV110 | `bank-entry.reverse-posting` | The exact negation, 4100 −6.00 included |
| DV113 | — | A line without a tax category naming CAR-A | `tax.deduction-not-applicable` (`lines[0].taxDeduction`, rule `deductible-tax-only`), raised by the bank handler: without a category the engine is not asked |

## 10. Simulate, replay and contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| DV120 | Each command scenario above | Simulated | The same events, entries, warnings and number previews as the commit; nothing written; no number drawn |
| DV121 | A company with deductions, postings, filings and amendments | Replay | Identical state of every stream and row (records, documents, `tax-returns.deductions`, tax return lines) |
| DV122 | Events from before this change | Replay; their returns | Unchanged (DV87) |
| DV123 | A posting naming CAR-A and a concurrent `tax.set-deduction-percent` (or `tax.update-deduction`) of CAR-A | Both commit | The later commit reruns with the committed record (read set) |
| DV124 | — | `contracts/` and `docs/system/reference/` | Regenerated; the new commands, events, fields and the decision rule appear; `python3 tools/system-docs.py generate` leaves no diff |

## Invariants (property-tested)

1. For every posted purchase or bank line with tax T at percentage p: D = round(T × p / 100, currency precision,
   half away from zero), N = T − D, |D| ≤ |T|, and D and N have T's sign or are 0.
2. Per tax group, in the accounting currency: the deductible line is D_acc (the conversion of Σ D); the reverse-charge
   line is −T_acc; the non-deductible lines add up to T_acc − D_acc, and none is 0.00. Every entry balances. The
   payables line's document-currency amount equals that of the same document posted without deductions; its
   accounting amount is the negated sum of the other lines, in which each tax group's tax is converted on its own, so
   it differs from that only when a deduction splits a tax group (DV34a).
3. Without a deduction and at 100 %, every event, entry and tax line is byte-identical to today's (generated
   documents, both kernels): new members are left out of the JSON when null.
4. A credit memo of an invoice posts exactly the negation of the invoice's lines (accounts, dimensions, amounts): it
   copies the posted deduction, whatever the deduction records say then. A reversal negates its standalone credit memo
   exactly.
5. In any period, `Deducted` boxes over purchase lines equal what `Booked` puts on the deductible accounts, so the
   settlement needs no rounding beyond today's allowance. KMD: box 5 = Σ deducted of normal and reverse-charged
   purchases; 5.3 (5.4) = Σ deducted of the lines whose deduction is `car-business` (`car-partial`).
6. A box's count is at least 1 whenever its amount is not 0. The KMD file has `numberOfCars`
   (`numberOfCarsPartial`) ≥ 1 whenever it has `carsVat` (`carsPartialVat`), and no file has a cars or count element
   without `inputVatTotal`: the format refuses such a return.
7. Every listed INF B row has |VAT deducted| ≤ |total| with the same sign (INFB7, INFB16); no listed row deducts 0.00
   while its tax is not 0.00.
8. A line that names a deduction or `NONE` never asks the default rule; an unbound rule answers the vendor's default;
   the rule is never asked for lines whose treatment deducts no tax or that post a receipt (matched, return and charge
   lines), and those lines never carry a deduction.
9. Replay rebuilds identical state; simulate returns what commit writes and writes nothing.
10. A posting and a concurrent change of the deduction it names: the later commit reruns with the committed record.
11. Counts alone never make an amendment needed: a difference in counts only files nothing and leaves the next step as
    it was.
12. A line's percentage is the deduction's row valid on the line's rate day; setting a percentage never changes a
    posted document.

## Reversals

- Posted documents stay immutable: an invoice is corrected by `purchase.post-credit-memo`, which copies its split
  (DV50); a standalone credit memo by `purchase.reverse-credit-memo` (DV52); a bank posting by
  `bank-entry.reverse-posting` (DV112). A wrong deduction on a posted invoice is corrected by a credit memo and a new
  invoice (DV55, DV56).
- Deductions, the vendor's default and the rule binding are master data and settings with version history: changed by
  `tax.update-deduction`, `tax.set-deduction-percent`, `vendor.update` (or `vendor.restore-version`) and
  `rule-binding.set`. A deduction is never deleted; one no longer used gets an end date.

## Simulate

Every new command (`tax.create-deduction`, `tax.set-deduction-percent`, `tax.update-deduction`) and every changed one
(the posting commands, the vendor commands, the filing commands) simulates on the same code path as commit. The
purchase forms show the split and the defaulted deduction from the live simulation; the deduction form shows the
kind's default the same way.

## Replaceable rules (ADR 0041)

| Rule | Bindable | Request → result | Built-in | Check | Outside replacement |
| --- | --- | --- | --- | --- | --- |
| `finance.tax-deduction-default`: which deduction a purchase or bank line without one gets | yes, decision rule (`rule-binding.set`, labels in *Labels*) | `TaxDeductionDefaultRequest` → `TaxDeductionDefaultResult` (contract names above) | the vendor's `defaultTaxDeduction` | null or a finance code other than `NONE`; a code without a record refuses the posting | name `taxDeduction` (or `NONE`) on every line of `purchase.post-invoice`, `purchase.post-standalone-credit-memo`, `bank-entry.post-to-account`; keep the records with `tax.create-deduction`, `tax.set-deduction-percent`, `tax.update-deduction` |
| `finance.tax-deduction`: the deductible percentage | no, statutory (tax law; localizations refine it) | `TaxDeductionRequest` → `TaxDeductionAnswer` | the record's percentage on the line's rate day, or 100 | 0–100, at most two decimals | — |
| `finance.tax-deduction-kinds`: what kinds of limit a company's country has | no, statutory (localization data) | `TaxDeductionKindsRequest` → `TaxDeductionKind` list | none | see *Model* | — |

The posted marker `TaxDeductionDefault` names the rule that gave a line's deduction. With no binding and no provider,
every existing scenario passes unchanged (ADR 0041).

## Country-neutral core

The core (Finance, Purchasing, TaxReturns, Banking) knows deductions, kinds as opaque codes, a deducted measure, a
count of deductions in use and a partial-deduction code. It names no country, no car and no form. Estonia lives in
`Localization.EE`: the kinds `car-partial` and `car-business` with their § 30 labels, default and bounds (the slot's
answer); the KMD rules of boxes 5, 5.3 and 5.4 with their counts; INF B's code 11; the XML elements and the filing
stand-in's checks. The architecture test (no country codes in the core) holds.

## Approved specs that change

- `docs/specs/slice-3/tax-returns.md` §5: box 5 "tax of purchases, normal and reverse charge (all deducted in this
  slice)" becomes the VAT deducted (DV81); 5.3 and 5.4 leave the "no rules in this slice" row; "Not in this slice" no
  longer lists 5.3/5.4 and partial deduction. K45 stands (28 box codes).
- `docs/specs/vat-returns-history.md` decision 5: the box code lists stand; "every other box has KMD6's rule" now
  carries the new rules of 5, 5.3, 5.4 and INF B's code 11 into KMD4/KMD5 periods (DV86); VH11–VH14 stand.
- `docs/specs/vat-returns-web.md` VR10: the layout of 5.3/5.4 also carries the count labels (an addition).
- `docs/specs/standalone-credit-memos.md`: standalone credit memo lines take a deduction (DV51–DV53); SCM scenarios
  stand.
- `docs/specs/bank-web.md` (increment 10): the VAT split of a line (its model, lines 72–80) gains the deduction
  (DV110).
- `docs/design/estonian-compliance.md`, row "Cars in 5.3/5.4 require a declared number of cars … Company setting":
  per-car deduction records instead (Q1). Increment 8b changes the row.
- In the implementing PRs: `docs/system/components/Localization.EE.md` (box table and known limits),
  `Modules.Finance.md`, `Modules.Purchasing.md`, `Modules.TaxReturns.md`, `Modules.Banking.md`, `Web.md`, and the slot
  list of `docs/system/architecture.md`; the code comments that say otherwise (`PostedPurchaseTaxLine`,
  `Kmd6Format.BodyElements`, `TaxReturnMeasure.Tax`).

## Increments

Each is one to three hours of agent work, with its own tests, docs and contracts. DV120–DV124 apply to every
increment for what it adds.

| # | Increment | Scenarios | Depends on |
| --- | --- | --- | --- |
| 1 | **Finance: VAT deduction records.** Kinds slot with its check; record with its dated percentages; `tax.create-deduction`, `tax.set-deduction-percent`, `tax.update-deduction`; events, projection; reads (lookup with `NONE`, record, list, kinds); errors with en/et texts | DV1–DV10 | — |
| 2 | **Finance: engine split.** `finance.tax-deduction`; request/calculation fields; the percentage read on the rate day; `tax.deduction-not-found`, `tax.deduction-not-applicable`; the warning; new facts | DV20–DV24, DV26–DV28 | 1 |
| 3a | **Purchasing: invoices with a deduction.** Line field; grouping by deduction; deductible and non-deductible lines; posted fields and JSON; receipt-line refusal; warning | DV30–DV32, DV35–DV39 | 2 |
| 3b | **Purchasing: foreign currency and explain.** Accounting split and remainder; both explainers; view hint | DV33, DV34, DV34a, DV40 | 3a |
| 4 | **Purchasing: credit memos and corrections.** Copy on `purchase.post-credit-memo`; standalone; reversal; the ledger parts of DV55/DV56 | DV50–DV52, DV54–DV56 | 3a |
| 5 | **Default rule and vendor default.** `finance.tax-deduction-default` (request, result, built-in, check, `.DecisionRule`); vendor field; marker; facts | DV60–DV66, DV53 | 3a |
| 6 | **Tax returns core: deducted VAT and the annex code.** Line fields and `From`; `Booked`; `Deducted` measure; `DeductionKinds`; `PartialDeductionCode`; documents that deduct nothing | DV70–DV72, DV74, DV77 | 3a |
| 7 | **Tax returns core: counts.** `TaxReturnCount`; the deductions row; counting; box value, layout, difference; counts never make an amendment needed | DV73, DV75, DV76, DV78, DV79 | 1, 6 |
| 8a | **Localization.EE: kinds and KMD rows.** Kinds answer; boxes 5, 5.3, 5.4 with counts and INF B code 11 in KMD4–6; the settlement; the KMD parts of DV55/DV56 | DV80, DV81, DV82 (boxes, INF B rows), DV83, DV84, DV86 (boxes), DV88, DV90 | 1, 4, 6, 7 |
| 8b | **Localization.EE: the KMD file.** Count elements; the format refusal; the filing stand-in; golden file and the optional XSD test; Localization.EE.md and the design doc row (Q1) | DV82 (file), DV85, DV86 (file), DV87, DV89, DV91 | 8a |
| 9 | **Web.** Deductions pages and the percentage table; line column and placeholder; vendor field; posted pages; counts on the VAT page; i18n; parity | DV100–DV106 | 1–8b |
| 10 | **Bank postings** (last; may wait) | DV110–DV113 | 2, 5, 6 |

## Known limits

- Counts are informative. Creating a deduction with past use dates, or changing a deduction's dates, raises no
  `vat.amendment-due`, and counts alone never make an amendment needed (DV75, DV79): a filed period shows a new count
  only when it is amended for another reason. The VAT amounts never change this way.
- Setting a percentage from a past date changes no posted document (as `tax.set-rate`); a document posted after it
  reads it on its own rate day, so a late invoice gets the percentage of its own date.
- A deduction's kind cannot change. A car whose use changes (partly → only for business) gets a new record from the
  day of the change, and the old one ends the day before. A change on the 1st of a month counts the car once in each
  month; a change during a month counts it in both rows of that month, as it was used both ways in it.
- A month whose box 5 nets to 0.00 while 5.3 or 5.4 does not (DV91, e.g. a correction by credit memo) cannot be
  filed: it needs another purchase in the month, or the correction moved to another month. Whether an explicit 0.00
  in `inputVatTotal` satisfies KMDP37/38 is a question for EMTA, a follow-up.
- Limited VAT payers (KMDP33–36) are not checked.
- A vendor's default applies to every eligible line of its invoices; a line for something else (e.g. a van's
  insurance on the same invoice) needs `NONE`.

## Not in this change

- The § 32 pro rata and § 29(4) for other mixed use: `finance.tax-deduction` is the seam; no provider.
- § 30(7)/(8) adjustments when a car's use changes within two years (boxes 10/11).
- Import VAT (5.1) and fixed assets (5.2). #142 decides how the VAT not deducted on a car bought as an asset enters
  its cost.
- An Estonian kind for entertainment and staff costs (§ 30(1)): a deduction without kind at 0 % works now (DV37).
- VAT not deducted as stock cost: lines that post a receipt (matched, return and charge lines) refuse a deduction
  (`docs/specs/orders.md` keeps it out).
- Output VAT or fringe benefit tax on private use of a car.
- Bank entry rules and e-invoice extraction proposing a deduction (an e-invoice would need a structured vehicle field
  first, design rule 7).
- Demo data with cars; a cost report per car.
- The data-based return from 2027 (#81): it reads the same line data and counts.
- Committing the XSD (tax-returns open question 9).

## Questions for Villem

1. **The number of cars comes from per-car records, not a company setting.** `docs/design/estonian-compliance.md`
   lands "Cars in 5.3/5.4 require a declared number of cars" as a *company setting*. This spec derives the count from
   the per-car VAT deduction records: the cars in use in the period, plus any car a line names. The company keeps a
   car's dates instead of typing a number every month, and the count can never be missing when there is VAT (KMDP39/40).
   **Recommendation:** approve; increment 8b changes the row's "Where it lands" to "Per-car VAT deduction records
   (count derived)".

   **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
   the number of cars comes from the per-car records. The design doc row changes with increment 8b. Nobody has to type
   the number each month.
2. **Correcting the workaround invoice in your books.** The issue asks to correct it by reversal. It is live data, so
   it is yours to do. **Recommendation:** if its month is not filed, do DV55 once increments 1–4 and 8a are on main
   (a credit memo in the same month without a vendor number, marked an internal correction, then the invoice posted
   again with the car's deduction). If the month is filed, leave it: the ledger totals, box 5 and the INF B VAT are
   right; only 5.4, its count and code 11 are missing. Correcting it in the current month (DV56) puts that month's car
   VAT into the current month's 5.4, and dating the credit memo in the filed month amends it and moves the VAT to the
   current month: both are worse than leaving it.

   **Waiting for Villem** (left open by the decision lead, 22 Dec 2026; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)).
   It holds back only the correction of that invoice in the live books. No increment waits for it.

## Labels

| Item | en | et |
| --- | --- | --- |
| Record / list | VAT deduction / VAT deductions | Sisendkäibemaksu mahaarvamine / Sisendkäibemaksu mahaarvamised |
| `tax.create-deduction` / `tax.update-deduction` / `tax.set-deduction-percent` | Create VAT deduction / Change VAT deduction / Set VAT deduction percentage | Loo KM mahaarvamine / Muuda KM mahaarvamist / Määra KM mahaarvamise protsent |
| `code`, `name`, `kind`, `percent` | Code, Name, Kind, Deductible % | Kood, Nimetus, Liik, Mahaarvatav % |
| `inUseFrom`, `inUseUntil`, `validFrom` | In use from, In use until, Valid from | Kasutusel alates, Kasutusel kuni, Kehtib alates |
| Hint `code` | A short code, e.g. CAR-1. It shows in journal texts, so not a person's name. | Lühike kood, nt AUTO-1. See on näha kannete tekstides, seega mitte inimese nimi. |
| Hint `name` | What the limit is for, e.g. a vehicle's make and registration plate, or client entertainment; not a person's name. | Milleks piirang on, nt sõiduki mark ja registreerimisnumber või kliendi vastuvõtt; mitte inimese nimi. |
| Hint `kind` | The kind of limit as the company's country defines it; it decides the VAT return row. It cannot be changed later. | Piirangu liik ettevõtte riigi reeglite järgi; see määrab käibedeklaratsiooni rea. Hiljem muuta ei saa. |
| Hint `percent` | Left empty: the kind's default. | Tühjaks jättes liigi vaikimisi protsent. |
| Line `taxDeduction`; `deduction` (set percentage) | VAT deduction | KM mahaarvamine |
| Hint `taxDeduction` | The limit on this line's input VAT. Empty: the vendor's default. NONE: all VAT is deducted. | Rea sisendkäibemaksu piirang. Tühi: hankija vaikimisi väärtus. NONE: kogu käibemaks arvatakse maha. |
| `NONE` row | No restriction: all VAT deducted | Piiranguta: kogu käibemaks arvatakse maha |
| Vendor `defaultTaxDeduction` | Default VAT deduction | Vaikimisi KM mahaarvamine |
| Hint `defaultTaxDeduction` | Used on this vendor's invoice lines that name none. | Kasutatakse selle hankija arve ridadel, kus seda pole märgitud. |
| Kind `car-partial` | Passenger car used partly for business (VAT Act § 30(3)) | Osaliselt ettevõtluses kasutatav sõiduauto (KMS § 30 lg 3) |
| Kind `car-business` | Passenger car used only for business, as a taxi or for driving lessons (VAT Act § 30(4) p 3–5) | Ainult ettevõtluses, taksona või õppesõiduks kasutatav sõiduauto (KMS § 30 lg 4 p 3–5) |
| Count (5.3, 5.4) | Number of cars | Autode arv |
| Rule `finance.tax-deduction-default`: label | VAT deduction of a purchase line | Ostu rea KM mahaarvamine |
| Rule `finance.tax-deduction-default`: description | The VAT deduction of a purchase or bank line that names none. Built-in: the vendor's default VAT deduction. | Ostu- või pangarea KM mahaarvamine, kui real seda pole. Sisseehitatud reegel: hankija vaikimisi KM mahaarvamine. |
| Facts | VAT deduction; Deduction kind; Deductible (%); Deductible % valid from; VAT deducted; VAT not deducted; Deduction source (line, default, mixed); Deduction rule | KM mahaarvamine; Mahaarvamise liik; Mahaarvatav (%); Mahaarvatav % kehtib alates; Maha arvatud käibemaks; Maha arvamata käibemaks; Mahaarvamise allikas (rida, vaikimisi, segamini); Mahaarvamise reegel |
| `tax.deduction-code-invalid` | The VAT deduction code must be 1–20 capital letters, digits, dots, hyphens or underscores, and not NONE. | KM mahaarvamise kood peab olema 1–20 suurtähte, numbrit, punkti, sidekriipsu või alakriipsu ega tohi olla NONE. |
| `tax.deduction-name-required` | The VAT deduction needs a name. | KM mahaarvamisel peab olema nimetus. |
| `tax.deduction-duplicate` | A VAT deduction with this code already exists. Next: change the existing one. | Selle koodiga KM mahaarvamine on juba olemas. Edasi: muuda olemasolevat. |
| `tax.deduction-not-found` | The VAT deduction {deduction} does not exist. Next: create it first, or pick another. | KM mahaarvamist {deduction} pole. Edasi: loo see kõigepealt või vali muu. |
| `tax.deduction-kind-unknown` | The company's country has no VAT deduction kind {kind}. Next: leave the kind empty or pick one from the list. | Ettevõtte riigi reeglites pole KM mahaarvamise liiki {kind}. Edasi: jäta liik tühjaks või vali loendist. |
| `tax.deduction-percent-invalid` | Give a deductible percentage from {min} to {max}, with at most two decimals. | Sisesta mahaarvatav protsent vahemikus {min}–{max}, kuni kahe komakohaga. |
| `tax.deduction-dates-invalid` | The VAT deduction cannot end before it starts. | KM mahaarvamine ei saa lõppeda enne, kui see algab. |
| `tax.deduction-not-applicable` | Only input VAT can be limited, and this line has none to deduct ({category}). Next: remove the VAT deduction from the line. | Piirata saab ainult sisendkäibemaksu, kuid sellel real pole midagi maha arvata ({category}). Edasi: eemalda realt KM mahaarvamine. |
| `purchase.deduction-on-receipt-line` | A line that names a receipt, a return or a charged receipt cannot limit its VAT deduction. Next: post the cost on a line of its own. | Real, mis viitab vastuvõtule, tagastusele või lisakulu vastuvõtule, ei saa KM mahaarvamist piirata. Edasi: kirjenda kulu eraldi real. |
| `localization.ee.kmd-cars-without-input-vat` | The {version} VAT return has {amount} in row {box} but nothing in row 5, and the tax authority refuses that. Next: post the month's other purchases, or move the correction to a month with input VAT. | {version} käibedeklaratsiooni real {box} on {amount}, kuid real 5 pole midagi, ja sellist deklaratsiooni maksuamet vastu ei võta. Edasi: kirjenda kuu teised ostud või vii parandus kuusse, kus on sisendkäibemaksu. |
| Warning `tax.deduction-not-in-use` | {deduction} is not in use on {date}: it is in use from {from}[ until {until}]. | {deduction} pole {date} kasutusel: see on kasutusel alates {from}[ kuni {until}]. |
