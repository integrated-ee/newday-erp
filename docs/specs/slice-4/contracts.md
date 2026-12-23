# Slice 4 — recurring contracts

**Goal.** A service company bills its subscriptions without anyone touching them: it records a contract per customer
with lines and a billing interval, raises prices by an index once a year, and a scheduled billing run posts one sales
invoice per due billing period through the existing `sales.post-invoice`, giving the sales engine the period's end as
the supply date once the period is over. A credited period is billed again only by a person.

**Status.** Draft by the contracts test author, 1 Dec 2026 (night-3 brief). Agents build from it; Villem reviews
afterwards (changes after review become follow-up issues).

**Issues.** #77 (recurring contracts: contract lines, periods, indexation, billing run as a scheduled plan). Built on the
scheduler (#38, schedules run as the principal who last saved them, #194 item 35) and sales invoices (#65). No link to
projects (#291) yet.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, journal lines
(debit positive) or a typed error (`code`, field). Amounts in EUR (the base currency) unless stated. Every scenario is
also simulated: the simulation returns the same events, lines and number preview and writes nothing (design rule 3).

## Model

- **Module.** A new core module `NewDay.Modules.Contracts` (module name `contracts`, contract prefix `contract.*`),
  country-neutral, referencing finance and sales through their public types; sales and finance do not know it. It ships
  in the server after sales.
- **Contract** (versioned record `contracts.contract/{company}:{code}`, state `ContractState`): a code (1–20 of
  `A–Z 0–9 . - _`), customer, description, start date, optional end date, billing interval (`Monthly`, `Quarterly`,
  `Yearly`), billing timing (`InAdvance`, `InArrears`), currency (resolved to the company's base currency when not
  given), optional reference, lines (description, quantity, unit price, product posting group, optional tax category,
  optional dimensions — the fields of a sales invoice line), the indexations (effective-from date and percent) and an
  optional **bill-from** date: the first period to bill, for a contract already billed elsewhere until then (null = the
  start date). Customer, start, interval, timing and currency are fixed once created; description, lines, reference,
  end date and bill-from change with `contract.update`; prices change by index with `contract.index-prices`.
- **Bill-from and open periods.** Bill-from must be a period start of the contract. No run and no `contract.bill-period`
  ever bills a period that ends before bill-from. `contract.create`, and `contract.update` when it gives a bill-from,
  refuse `contract.first-period-not-open` when the first period to bill (the one starting on bill-from, else the first
  period) ends before the start of the company's first open accounting period, on `billFrom` when given, else on
  `startDate`. This catches a mistyped year (2006) and a backdated contract that would bill its history silently.
- **Billing periods** are anchored on the start date: period *k* (from 0) runs from `start.AddMonths(k × m)` to the day
  before `start.AddMonths((k + 1) × m)`, with *m* = 1, 3 or 12 (`DateOnly.AddMonths` clamps to the month's last day,
  always counted from the original start, so 31 Jan gives 28 Feb, then 31 Mar). A period is **due** on its start date
  (in advance) or on its end date (in arrears). With an end date, the last period is the one ending on it; the end date
  must be a period end (no proration in this slice).
- **Prices of a period.** A line's unit price for a period is its unit price with every indexation effective on or
  before the period's start applied in date order, each step `round(price × (100 + percent) / 100)` to the currency's
  precision, half away from zero (`ContractPricing.UnitPrice`). Changing the lines with `contract.update` changes the
  base prices; indexations stay and apply on top.
- **Billing ledger** (event-sourced stream `contracts.billing/{company}:{code}`, state `ContractBillingState`): every
  period invoiced, in order, with its invoice number, net and, once credited, the credit memo. A period is *invoiced*
  while it has an invoice without a credit memo; a period whose only invoices are credited is *credited*.
- **Billing.** `contract.run-billing` (billing date, optional contract code) finds every period that is due on or
  before the billing date, has never been invoiced and lies within the contract's end date, ordered by due date, then
  contract code, then period start, and bills at most **50** of them in this run. Each runs `sales.post-invoice` as a
  follow-up step of the same plan (sync reactor), so the invoice is numbered, taxed and posted by the existing sales
  engine and the period is marked invoiced in the same transaction (`contract.period-invoiced`). If any invoice is
  refused (closed period, setup), the whole run is refused and nothing is marked. When it billed something, the run
  records `contract.billing-run-completed` {billing date, contract code, invoiced, remaining} on stream
  `contracts.run/{company}:{billing date}`; with nothing due it is accepted with no event (a daily schedule never fails
  for lack of work). Credited periods are never billed by a run. *Amended by §9 (#304):* a run chooses its 50
  periods round by round per contract (§9 decision 5) and still bills them in the order above. A scheduled run over all
  contracts leaves out the contracts its scheduled input found refused (`refused`), records each of them and shows it
  in the queue. Every run stays one atomic plan. The run records `contract.billing-run-completed` when it billed or
  refused something, with the optional count `refused`.
- **Step budget.** A plan has at most 100 steps (`PlanRunner`, kernel `MaxSteps`), counting follow-ups; a run takes
  1 + up to 50 steps and a scheduled occurrence adds `schedule.record-run`, so one run in an occurrence takes at most
  52. Handlers do not see the plan, so a run cannot cap itself against what is left of it. Instead the contracts module
  validates `schedule.create` and `schedule.update`: a schedule with more than one `contract.run-billing` step is
  refused `contract.run-billing-once-per-schedule` (on `steps[i].command` of the second one). A plan submitted directly
  that exceeds the budget is refused by the kernel (`kernel.invalid-plan`) as a whole; nothing commits.
- **The invoice of a period:** customer of the contract; posting date = the billing date; document date left empty
  (= posting date); due date left empty (customer's terms); **supply date = the period's end when the period has ended
  by the billing date (period end ≤ billing date), otherwise left empty** (the service is not yet supplied, so the
  document date stands in for it). Contracts pass these facts only; the tax category's tax point rule decides the tax
  date. In the Estonian pack's terms (earliest of supply and payment) the VAT date is min(billing date, period end);
  currency of the contract; reference = the
  contract's reference, else its code; one invoice line per contract line, in order, with the line's description
  followed by `" (yyyy-MM-dd – yyyy-MM-dd)"` (the period's start and end, en dash U+2013), its quantity, the period's
  unit price, product posting group, tax category (left empty → the sales defaulter decides, spec vat-from-item) and
  dimensions.
- **Billing one period.** `contract.bill-period` (code, period start, billing date) bills one period now, as above, when
  it is not invoiced: a period not yet due (bill early) or a credited period (bill again). It is the only way a credited
  period is billed again.
- **Crediting.** `sales.post-credit-memo` of a contract invoice (the existing compensating command) records
  `contract.period-credited` in the same transaction. Nothing else changes.
- **Scheduled.** A schedule (`schedule.create`) with the step `contract.run-billing` and arguments `{}` (or
  `{"contractCode": …}`) runs billing on its recurrence. The scheduled input `ContractBillingInput` sets the billing date
  to the occurrence's date in the schedule's time zone (it does no I/O; *amended by §9 (#304):* for a run over all
  contracts it also pre-checks the due contracts by simulation and fills `refused`). The plan runs as the schedule's principal (#194
  item 35), so the invoices are audited as that principal's, inside the occurrence's plan. Billing never sends anything
  by itself; the posted invoice goes the normal way (night-3 brief).

Test data: company EE (Demo OÜ, base EUR, fiscal year 2026, Estonian pack applied: receivables 1200, SERVICES revenue
3000, STANDARD 24 % to 2410, series SI and SC), customer **C** "Acme OÜ" (DOMESTIC, 14 days) and customer **D**
"Beta OÜ" (DOMESTIC, 14 days).

| Contract | Customer | Terms | Lines |
| --- | --- | --- | --- |
| **CT-1** "Hosting and support" | C | from 1 Nov 2026, monthly, in advance, EUR | L1 "Hosting" 1 × 49.90; L2 "Support hours" 5 × 60.00 (SERVICES, STANDARD): net 349.90 a month |
| **CT-2** "Maintenance" | D | from 1 Oct 2026, quarterly, in arrears | "Maintenance" 1 × 900.00 (SERVICES, STANDARD) |
| **CT-3** "Licences" | C | from 1 Sep 2026, monthly, in advance | "Licence" 10 × 1.11 (SERVICES, STANDARD) |

## 1. Contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| C1 | C | `contract.create` CT-1 | Record version 1 with exactly those values, currency `EUR`, no end date, reference null, no indexations; one event `contract.created` {CT-1, C} into `contracts.directory/{company}` (open question 13); no journal entry, no number |
| C2 | C | `contract.create` with a malformed code (`ct 1`); CT-1 again; a blank description; an unknown customer; no lines; a blank line description; quantity 0 or with 7 decimals; unit price −1 or with 7 decimals; an unknown product posting group; an unknown tax category; currency `XYZ`; an end date before the start; end date 15 Dec for CT-1 | `contract.code-invalid` (`code`); `contract.exists` (`code`) suggesting `contract.update`; `contract.description-required` (`description`); `customer.not-found` (`customerId`); `contract.lines-required` (`lines`); `contract.line-description-required` (`lines[1].description`); `contract.line-quantity-invalid` (`lines[0].quantity`); `contract.line-unit-price-invalid` (`lines[0].unitPrice`); `posting.group-not-found` (`lines[0].productGroup`); `tax.category-not-found` (`lines[0].taxCategory`); `currency.not-found` (`currency`); `contract.end-date-invalid` (`endDate`); `contract.end-date-not-period-end` (`endDate`); errors of one command together |
| C3 | — | Periods | Monthly from 1 Nov 2026: 1–30 Nov, 1–31 Dec, 1–31 Jan 2027. Quarterly from 1 Oct 2026: 1 Oct–31 Dec. Yearly from 15 Mar 2026: 15 Mar 2026–14 Mar 2027. Monthly from 31 Jan 2027: 31 Jan–27 Feb, 28 Feb–30 Mar, 31 Mar–29 Apr. Due: in advance the start, in arrears the end |
| C4 | CT-1 version 1 | `contract.update` lines [L1, "Support hours" 8 × 60.00]; then description null and end date 31 Jan 2027; then end date given as explicit null | Version 2 with the new lines; version 3 with end date 31 Jan 2027 and the description kept; version 4 open-ended. An update that changes nothing saves nothing; stale `expectedVersion` → `contract.version-conflict` (`expectedVersion`); unknown code → `contract.not-found` (`code`) suggesting `contract.create`; line errors as C2 |
| C5 | CT-1, November and December invoiced | `contract.update` end date 30 Nov; end date 15 Dec | `contract.end-date-billed` (`endDate`) suggesting `sales.post-credit-memo`; `contract.end-date-not-period-end` (`endDate`). After December's invoice is credited, end date 30 Nov is accepted |

## 2. Billing runs

| # | Given | When | Then |
| --- | --- | --- | --- |
| C6 | CT-1 | `contract.run-billing` billing date 1 Nov | A `sales.post-invoice` step posts SI-1 to C: posting 1 Nov, no supply date (November has not ended), reference `CT-1`, lines "Hosting (2026-11-01 – 2026-11-30)" 1 × 49.90 and "Support hours (2026-11-01 – 2026-11-30)" 5 × 60.00 (SERVICES, STANDARD); net 349.90, VAT 83.98, total 433.88; VAT date 1 Nov (EE pack); due 15 Nov. Lines: 1200 debit 433.88 (party C), 3000 credit 349.90, 2410 credit 83.98. `contract.period-invoiced` {CT-1, 1 Nov, 30 Nov, SI-1, 349.90, EUR}; `contract.billing-run-completed` {1 Nov, null, 1, 0}; billing ledger [1–30 Nov SI-1] |
| C7 | CT-1 | Simulate C6 | The same steps, events and lines with the number preview SI-1; nothing written (issue #77 "simulate equals commit") |
| C8 | CT-1; CT-2 | Billing date 31 Oct; CT-2 on 30 Dec; CT-2 on 31 Dec | Nothing due: accepted, no event, no number; nothing due; SI-1 to D "Maintenance (2026-10-01 – 2026-12-31)" 1 × 900.00, supply and VAT date 31 Dec, net 900.00, VAT 216.00, total 1116.00 |
| C9 | C6 done | Run 1 Nov again (a new command); run 1 Dec | Nothing (November is invoiced); SI-2 for 1–31 Dec only, no supply date, VAT date 1 Dec (EE pack) |
| C10 | CT-3, never billed | Run 1 Nov | SI-1, SI-2, SI-3 for September, October and November in period order, each posted 1 Nov and net 11.10; supply dates 30 Sep and 31 Oct (ended periods) and none for November; VAT dates (EE pack) 30 Sep, 31 Oct and 1 Nov |
| C11 | CT-1 and CT-2, never billed | Run 31 Dec | Ordered by due date, then contract code: SI-1 CT-1 November (due 1 Nov), SI-2 CT-1 December (due 1 Dec), SI-3 CT-2 Q4 (due 31 Dec) |
| C12 | CT-1 and CT-2 | Run 31 Dec for contract CT-2 only; for `CT-9` | Only CT-2 billed (SI-1); `contract.not-found` (`contractCode`) |
| C13 | CT-1 ending 30 Nov; CT-4 for C starting 1 Dec | Run 30 Nov; run 1 Dec | CT-1 November and nothing for CT-4 (not started); then CT-4 December only — CT-1 has no December |
| C14 | 51 contracts CT-01…CT-51 for C, each 1 × 10.00 monthly in advance from 1 Nov | Run 1 Nov; run 1 Nov again | SI-1…SI-50 for CT-01…CT-50, `contract.billing-run-completed` {1 Nov, null, 50, 1}; then SI-51 for CT-51, {…, 1, 0} |
| C15 | CT-1; November closed | Run 1 Nov | `period.closed`; no period marked, no number drawn |
| C16 | USD with rate 0.9 EUR on 1 Nov; contract CT-5 for C in USD, monthly in advance from 1 Nov, 1 × 100.00 | Run 1 Nov | SI-1 in USD: net 100.00, total 124.00, exchange rate 0.9, total in EUR 111.60; `contract.period-invoiced` with net 100.00 and currency USD |
| C17 | Contract CT-6 for C with a line without a tax category | Run 1 Nov | The invoice line gets STANDARD from the sales defaulter (spec vat-from-item) |
| C18 | Contract CT-7 for C with reference `PO-4711` | Run 1 Nov | The invoice's reference is `PO-4711` |

## 3. Indexation

| # | Given | When | Then |
| --- | --- | --- | --- |
| C19 | CT-1, November invoiced | `contract.index-prices` CT-1 3.5 % from 1 Dec; run 1 Dec | Version 2 with indexation {1 Dec, 3.5}, lines unchanged; SI-2: "Hosting …" 1 × 51.65 (49.90 × 1.035 = 51.6465), "Support hours …" 5 × 62.10; net 362.15, VAT 86.92, total 449.07; `contract.period-invoiced` net 362.15 |
| C20 | CT-3, never billed | Index 5 % from 1 Nov, then 5 % from 1 Oct; run 1 Nov | Indexations in date order; September 1.11 (net 11.10), October 1.17 (11.70), November 1.23 (12.30): each step is rounded (unrounded compounding would give 1.22) |
| C21 | CT-1, November invoiced | Index 0 %, −100 %, 100.5 % or 1.23456 %; from 15 Dec; from 1 Nov; from 1 Dec twice; unknown contract | `contract.index-percent-invalid` (`percent`); `contract.index-date-not-period-start` (`effectiveFrom`); `contract.index-date-billed` (`effectiveFrom`); `contract.index-exists` (`effectiveFrom`); `contract.not-found` (`code`) |
| C22 | CT-1, index 3.5 % from 1 Dec | `contract.update` lines [L1 at 50.00, L2] | From December, Hosting bills 51.75 (the index applies on top of the new base price) |

## 4. Credit and bill a period

| # | Given | When | Then |
| --- | --- | --- | --- |
| C23 | C6 done | `sales.post-credit-memo` SI-1 on 5 Nov | SC-1; `contract.period-credited` {CT-1, 1 Nov, SI-1, SC-1}; billing ledger [1–30 Nov SI-1 credited SC-1]. Run 1 Nov again: nothing; run 1 Dec: only December (SI-2) |
| C24 | C23 done | `contract.bill-period` CT-1 from 1 Nov, billing date 6 Nov | SI-2 for 1–30 Nov, posted 6 Nov, no supply date, VAT date 6 Nov (EE pack); `contract.period-invoiced` {…, SI-2}; billing ledger [Nov SI-1 credited SC-1, Nov SI-2] |
| C25 | CT-1 | `contract.bill-period` 1 Dec on 15 Nov (not due yet); then run 1 Dec | SI-1 for December posted 15 Nov, no supply date, VAT date 15 Nov (EE pack); the run bills only November (SI-2) |
| C26 | C6 done | Bill period 1 Nov (invoiced); 15 Nov (not a period start); 1 Jan 2027 for CT-1 ending 31 Dec; unknown contract | `contract.period-already-invoiced` (`periodStart`) suggesting `sales.post-credit-memo`; `contract.period-not-found` (`periodStart`); `contract.period-not-found` (`periodStart`); `contract.not-found` (`code`) |
| C27 | An invoice to C not from a contract | Credit it | No contract event |

## 5. Scheduled billing

The schedule `contract-billing` "Contract billing", one step `contract.run-billing` with arguments `{}`, daily at 06:00
`Europe/Tallinn` (04:00Z in November), created by the person `test-user`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| C28 | CT-1 and the schedule | The clock reaches 1 Nov 04:00:30Z | The occurrence is Succeeded; SI-1 for CT-1 posted 1 Nov (the occurrence's date in Tallinn), VAT date 1 Nov (EE pack); `contract.run-billing`, `sales.post-invoice` and `schedule.record-run` are audited in the occurrence's plan (`Schedules.PlanId`) with actor `test-user`, the schedule's principal (#194 item 35), not the scheduler; the principal check was asked for `contract.run-billing` |
| C29 | C28 | The next occurrence (2 Nov) | Succeeded with nothing billed: no new number |
| C30 | CT-1 and the schedule; the principal check refuses `test-user` | 1 Nov 04:00:30Z | Refused with the access error; no invoice, no number |
| C31 | CT-1 and the schedule; November closed | 1 Nov; then November reopened, 2 Nov | Refused with `period.closed`, nothing billed; on 2 Nov SI-1 for November posted 2 Nov, VAT date 2 Nov (EE pack) (missed billing catches up) |
| C32 | — | `ContractBillingInput` for an occurrence on 1 Nov with arguments `{"contractCode":"CT-1"}` (or a stale billing date); with another command | `contract.run-billing` {billing date 1 Nov, CT-1}, no errors, no I/O; `schedule.invalid-arguments`. *Amended by §9 (#304):* the input sets `refused` to null here, also when the arguments name it (a run for one contract is not pre-checked, and `new ContractBillingInput()` without a kernel never pre-checks); with arguments `{}` and a kernel the input pre-checks and fills it (C50) |
| C33 | CT-1 and the schedule | Two schedule workers tick at the same moment | One occurrence, one invoice (SI-1) |

## 6. Retries and concurrency

| # | Given | When | Then |
| --- | --- | --- | --- |
| C34 | C6 done | Retry C6 with the same command id | The stored result (SI-1 again, duplicate); nothing new written |
| C35 | CT-1, PostgreSQL | Two different `contract.run-billing` commands for 1 Nov at the same moment | November is invoiced once: one invoice SI-1, one `contract.period-invoiced`, SI's last number 1 |
| C36 | PostgreSQL | C6, C19, C23, C24 | The same events, lines and numbers as in memory |

## 7. Contracts, scopes and UI

| # | Given | When | Then |
| --- | --- | --- | --- |
| C37 | The command records | Build | The module handles exactly `contract.create`, `contract.update`, `contract.index-prices`, `contract.run-billing`, `contract.bill-period`; each with en and et labels on the command and every field (nested lines too); in the shipped contracts (REST, MCP, UI metadata) with module `contracts`; the server ships the module after sales; CI fails if `contracts/` drifts. *Amended by §9 (#304):* the module also records `contract.billing-refused` and `contract.billing-refusal-cleared`, and `contract.billing-run-completed` gains the optional member `refused`. The shipped `contract.run-billing` contract is unchanged: its new member `refused` is server-filled and left out of every generated contract |
| C38 | — | Authorize | `contract.create`, `contract.update`, `contract.index-prices` need the new scope `contract.write` ("Contracts" / "Lepingud"), which lists exactly these three (not `contract.*`); `contract.run-billing` and `contract.bill-period` need `sales.post` (they post sales invoices). The dev Accountant's Bookkeeping set gains `contract.*` |
| C39 | Signed in | Navigation and a contract | List "Contracts" ("Lepingud", query `contract.list`, filter `customerId`); record `contract` with lines, indexations and the billing ledger (periods with invoice and credit memo); actions: change, index prices, bill period |
| C40 | Every new error code | Message catalogue | `[Text]` in en and et; a `[NextStep]` in en and et for every code raised with a suggestion (#272) |

## 8. Bill-from, open periods and the step budget (review, 2 Dec)

| # | Given | When | Then |
| --- | --- | --- | --- |
| C41 | C | `contract.create` CT-H "Onboarded hosting" for C from 1 Jan 2026, monthly, in advance, 1 × 49.90, bill-from 1 Nov 2026; run 1 Nov | Record with bill-from 1 Nov; the run bills only November (SI-1), not January–October; `contract.bill-period` CT-H from 1 Oct → `contract.period-before-bill-from` (`periodStart`) |
| C42 | C | `contract.create` from 1 Jan 2006 (typo); from 1 Dec 2025 without bill-from; from 1 Dec 2025 with bill-from 1 Dec 2025; with bill-from 15 Nov 2026 (not a period start) or 1 Oct 2025 (before the start of a contract from 1 Dec 2025) | `contract.first-period-not-open` (`startDate`); the same (`startDate`); `contract.first-period-not-open` (`billFrom`); `contract.bill-from-not-period-start` (`billFrom`) for both. From 1 Dec 2025 with bill-from 1 Jan 2026 is accepted |
| C43 | January 2026 closed | Create from 1 Jan 2026 monthly; from 15 Jan 2026 monthly | `contract.first-period-not-open` (`startDate`): January ends before 1 Feb, the first open period; 15 Jan–14 Feb is accepted |
| C44 | CT-1 | `contract.update` bill-from 1 Dec; bill-from 1 Jan 2006; then January closed and an update of the description of a contract from 1 Jan 2026 | Version 2 with bill-from 1 Dec, the run on 1 Dec bills December and nothing for November; `contract.bill-from-not-period-start` (`billFrom`) for 1 Jan 2006 (not a period start of CT-1); on a contract from 1 Dec 2025 with bill-from 1 Jan 2026, bill-from 1 Dec 2025 → `contract.first-period-not-open` (`billFrom`); the description change is accepted (the check runs only when bill-from is given) |
| C45 | — | `schedule.create` with two `contract.run-billing` steps; `schedule.update` to two such steps; a schedule with one `contract.run-billing` and another step | `contract.run-billing-once-per-schedule` (`steps[1].command`) for both; the last is saved |
| C46 | 51 contracts due on 1 Nov and the daily `contract-billing` schedule | The 1 Nov occurrence; the 2 Nov occurrence | Succeeded with 52 audited steps in the occurrence's plan (the run, SI-1…SI-50, `schedule.record-run`); `remaining` 1; on 2 Nov SI-51 posted 2 Nov |
| C47 | 101 contracts due on 1 Nov | One plan of two `contract.run-billing` commands for 1 Nov | `kernel.invalid-plan` (the plan would take 102 steps); nothing written, no number drawn |
| C48 | CT-1, PostgreSQL | `contract.bill-period` CT-1 from 1 Nov and `contract.run-billing` 1 Nov at the same moment | November is invoiced once (SI-1, one mark); the other is rerun and bills nothing or is refused `contract.period-already-invoiced` |
| C49 | CT-1 with SI-1 for November, PostgreSQL | `sales.post-credit-memo` SI-1 and `contract.run-billing` 1 Dec at the same moment | Both commit: November credited (SC-1) and not billed again, December SI-2; the ledger [Nov SI-1 credited SC-1, Dec SI-2] |

## Invariants (property-tested)

- Every entry sums to zero; replay rebuilds identical state; every committed step has one audit record; simulate equals
  execute (the scenario DSL and `KernelProperties.Check`).
- **Never billed twice:** at any time a contract period has at most one invoice without a credit memo, and the net of
  each contract's uncredited invoices equals the net its billing ledger records as invoiced — also under retries (same
  command id), scheduled re-runs and concurrent runs on PostgreSQL.
- **Tax point facts:** every contract invoice's posting date is its billing date; its supply date is the period's end
  when period end ≤ billing date and empty otherwise; with the Estonian pack its VAT date is min(billing date, period
  end).
- **Runs never re-bill:** a run bills only periods never invoiced; a credited period stays credited until
  `contract.bill-period`.
- Invoice numbers stay gapless (SI-1…SI-n) whatever runs, credits and refusals happen.
- Every posted contract invoice has exactly one `contract.period-invoiced` mark, and every mark one posted invoice.
- No period ending before the contract's bill-from is ever invoiced.

## Not in this slice

- Proration (start or end inside a period), usage-based or metered lines, one-off charges, discounts, price lists.
- Suspending and resuming a contract, renewal and notice periods, automatic indexation from a published index (CPI);
  the percent is typed.
- Grouping several contracts of a customer onto one invoice; invoice per period only.
- Continuing a run of more than 50 periods automatically (the next run continues; see open question 4).
- Revenue deferral of invoices in advance (prepaid revenue accounts).
- A link to projects (#291) and to CRM quotes; demo data; Estonian pack content (no pack version change).
- Sending the invoice (e-invoice, e-mail): billing never sends; the posted invoice goes the normal way.

## Open questions (decided here)

1. **Module and names.** A new module `contracts` (`NewDay.Modules.Contracts`), contract prefix `contract.*`, records
   `contracts.contract`, streams `contracts.billing` and `contracts.run`. Contracts are identified by a code (like
   projects), not a GUID, because people and agents name them.
2. **Billing through sales.** Like project billing (#194 item 70): the run decides the periods and amounts and runs
   `sales.post-invoice` as follow-up steps of the same plan, so the sales contract stays unchanged, a caller cannot
   change a contract's price on the way, and invoice and "invoiced" mark commit together.
3. **One run is one atomic plan.** If one invoice is refused, the run is refused (the scheduled occurrence is recorded
   Refused with the errors, visible on the schedule) and the next occurrence bills everything due then, including what
   was missed (C31). Isolating each contract in its own plan would need the scheduler to run several plans per
   occurrence. Contracts are validated fully when saved so only later setup changes can refuse a run. **Known limit:**
   one bad contract stops the company's run until it is fixed; per-contract plans or skip-and-report, and alerting on
   refused occurrences, are a follow-up issue (orchestrator, 2 Dec). *Amended by §9 (#304) for a scheduled run over
   all contracts:* the scheduled input pre-checks each due contract by simulation; the run leaves out the ones found
   refused and records them, and the rest commits as one plan. A run is still refused whole when a contract that
   passed the pre-check is refused at commit.
4. **At most 50 periods per run**, because the kernel caps a plan at 100 steps (`PostgresKernelOptions.MaxSteps`) and
   each period is one step. The run reports what remains (`remaining`); the next run continues (a daily schedule
   catches up within days; a person can run again at once). An automatic continuation is a follow-up. *Amended by §9
   (#304):* the 50 are chosen round by round per contract, so one contract's backlog no longer keeps current
   contracts waiting.
5. **Periods anchored on the start date, no proration.** The end date must be a period end, and an end date before an
   invoiced period is refused until that invoice is credited (corrections by reversal).
6. **Contracts pass facts, the pack decides the tax point** (orchestrator, 2 Dec, after a VAT ruling by a second
   reviewer; replaces "tax point = the period's end"). The core knows no tax law: a period's supply is complete at its
   end, so the billing step gives the period's end as supply date only when the period has ended by the billing date,
   and leaves it empty otherwise. The category's tax point rule does the rest; in the Estonian pack's terms (earliest
   of supply and payment) that is min(billing date, period end): in advance the invoice date, in arrears the period's
   end. **Known inexactness:** an invoice in advance that is paid in a later tax period is declared early (never
   late); the exact rule needs prepayments with tax, which `docs/specs/slice-2/payments.md` defers.
7. **Posting date = the billing date**, also for periods billed late (catch-up): the invoice is issued that day; an
   ended period gives its end as supply date, so its VAT date (EE pack) still follows the period (a filed VAT period
   then gets an amendment, as for any late invoice).
8. **Indexation rounds to the currency's precision at each step.** Subscription prices are quoted in cents; a
   6-decimal unit price after a 3.5 % increase would print as 51.6465. Unit prices entered directly may still have 6
   decimals. Percent: more than −100, at most 100, not 0, at most 4 decimals.
9. **A credited period is not re-billed by runs.** An automatic run re-billing a credited invoice the next morning
   would surprise people (the credit may be a cancellation). A person bills it again with `contract.bill-period`
   (C24), which also bills a period early (C25).
10. **The invoice reference** is the contract's reference (the customer's order number) or, without one, the contract
    code, so the customer and the screens can tell which contract an invoice bills.
11. **Scopes.** Managing contracts is the new `contract.write`; billing posts sales invoices and needs `sales.post`
    (exact names in the scope catalogue; `contract.write` lists the three management commands by name, so it can never
    cover billing). The Bookkeeping set gets `contract.*`: like the projects commands, a permission set with
    `contract.*` (or `contract.run-billing` / `contract.bill-period`) can post sales invoices through billing even
    without `sales.*`; roles must be set up knowing that.
12. **The scheduled input** always sets the billing date to the occurrence's date (a stale date in the step's
    arguments is overwritten), so a schedule cannot keep billing an old date.
13. **How a run finds the contracts (implementer, ADR 0021).** A handler cannot list a record category and records
    publish no events, so `contract.create` also emits `contract.created` {code, customerId} into the company's
    directory stream `contracts.directory/{company}`, which a run for all contracts reads. This contradicts C1's "no
    event"; decided (orchestrator, 2 Dec): C1 expects that one event. Billing requests are recorded as
    `contract.billing-requested` per period (like `project.billing-requested`).
14. **Credit memos mid-period are allowed** (orchestrator, 2 Dec): a customer may cancel during a period. The credit
    memo carries its own date (its posting, document and VAT date are the day it is issued) and credits the invoice in
    full (no partial credit in this slice). The earlier conflict with sales' rule `credit-memo-on-or-after-invoice`
    falls away with open question 6: an invoice in advance has the invoice date as its VAT date, so C5, C23, C24, C34
    and C36 keep their credits on 5 Nov and 2 Dec.
15. **Bill-from** (orchestrator, 2 Dec, from the review): a backdated start date billed its whole history at the next
    run, silently. A contract onboarded from another system gives the first period to bill (`billFrom`, a period
    start); without it the start date is the first. The open-period check (C42–C44) refuses a first billed period that
    ends before the company's first open accounting period, so a typo or a forgotten bill-from cannot post into the
    past; it runs on create and when an update gives bill-from, so closing a year never blocks other changes.
16. **Step budget** (orchestrator, 2 Dec, from the review): handlers cannot see the plan's remaining steps, so the run
    cannot cap itself against them. The feasible rule is a module validator on `schedule.create` / `schedule.update`
    allowing one `contract.run-billing` step per schedule (C45): one run in an occurrence takes at most 52 of the 100
    steps (C46), leaving room for other steps with ordinary follow-ups. A plan submitted directly that exceeds the
    budget is refused atomically by the kernel (C47), which is safe.

## 9. A refused contract does not stop the billing run (#304)

**Status.** Draft by the orchestrator's spec agent, 13 Dec 2026. It was revised twice the same day: first on the
orchestrator's decision (no kernel change), then after the spec review (6 majors, 16 minors, no blockers). It is for
Villem's approval (`villem-approved`) and changes approved text of this spec, listed in 9.6. **Issue.** #304, from
the review of #77. **Follow-ups split out:**
- #740: a queue item for a refused occurrence of any schedule;
- #741: full error messages stored in `schedule.run-recorded`;
- #742: ADR 0021's directory hot spot and an index of active contracts by next due date.

**Problem.** A run over all contracts is one atomic plan (open question 3). One contract whose invoice is refused
stops every daily occurrence until someone fixes it, for example a customer blocked since the contract was saved, a
missing exchange rate or tax rate, or a posting setup that was removed. The only signal is a Refused occurrence on the
schedule. The run also takes the 50 periods that have been due longest, so a large backlog uses every slot for days
while current contracts wait.

### 9.1 Decisions

1. **The scheduled input pre-checks; the run skips what it was told is refused.** There is no kernel change.
   `ContractBillingInput.PrepareAsync` runs outside the deterministic core and may do I/O. For a run over all contracts
   it works in this order:
   1. **Period first.** It reads the billing date's accounting period from `request.State` (decision 6). If the
      period does not allow `sales.post-invoice`, the input pre-checks nothing, and the run refuses as C67 says.
   2. **The walk.** It reads the directory, the contracts and their ledgers from `request.State`, and walks the
      contracts that have a due period never invoiced. The order is the due date of the contract's oldest such
      period, then contract code (decision 5).
   3. **One simulation per contract met.** For each contract it meets, it simulates the existing single-contract run
      `contract.run-billing` (billing date, that contract code) through the kernel.
      - The simulation uses `request.Context` (the schedule's principal) and the command id
        `DerivedIds.For(tenant, "contract-precheck", occurrenceKey, code)`.
      - The schedule's stored scopes are not visible to the input. A scope problem therefore still shows up as the
        whole occurrence being refused, as today.
   4. **Listing refusals.** A contract whose simulation is refused goes into the new member `refused` of
      `RunContractBilling`, with its errors stripped as in decision 3. A refusal whose errors include a `policy.*`
      code is not listed: it is about the plan, not the contract, and the occurrence meets it as today.
   5. **Where the walk stops.** It stops after 50 contracts passed (the cap is then full, decision 5) or after 50
      contracts were refused (a bound on the simulations), whichever comes first.
   6. **A systemic refusal refuses the occurrence.** If at least 10 contracts were checked, every one was refused, and
      all with the same first error code, the input returns that error as its input error: the occurrence is Refused
      with it (C58). The error's field is rewritten to `steps[{i}].arguments`, and it gets the extra arg `contracts`
      (how many were checked). An example is a removed invoice series, which would otherwise give one queue item per
      contract.
   7. **The command it returns.** It sets `refused` to null when no contract is refused, so the command reads as
      before.

   `refused` is filled by the input only. The module declares it as a filled member next to `billingDate`
   (`ScheduledInput<RunContractBilling>(BillingDate, Refused)`), and the input always overwrites it, as it does the
   billing date (open question 12). A run for one contract is not pre-checked, and the input sets its `refused` to
   null.

   **Schedule arguments naming `refused`.** `schedule.create` and `schedule.update` do not refuse arguments that name
   `refused`, for example `{"contractCode": …, "refused": […]}`. A step is otherwise read as strictly as a command over
   REST and MCP, but what its scheduled input fills may be given ([currencies](../slice-2/currencies.md) 8.11, #1042). Such
   arguments are saved, but the input overwrites `refused` at every occurrence: the pre-check's list for a run over all
   contracts, null for a run for one contract. They never reach the run (C60).

   **Without a kernel or without state there is no pre-check.** `new ContractBillingInput()`, and a request with
   `State` null, give the command with `refused` null, and the run is atomic as today. `ServerApp` registers the input
   with a kernel factory.

   **Known limit:** each contract is simulated alone. The simulation does not run after the plan's earlier steps
   (other steps of the schedule, or other contracts' invoices). A refusal that only appears in combination refuses the
   whole occurrence (decision 8).
2. **The run handler.**
   - **Selection.** It selects the due periods of the contracts not in `refused`, in the fair-use order with the
     50-period cap counted over billed periods only (decision 5), and bills them as today.
   - **When the walk stopped early.** When `refused` holds 50 entries, the walk stopped before reaching every
     contract. The run then bills only contracts that come before the last listed one in the walk order. Their due
     periods that are left out count in `remaining`.
   - **Recording refusals.** For each entry in `refused` whose contract has a due, never-invoiced period, it emits
     `contract.billing-refused` itself (decision 3). An entry for a contract with nothing due, or for an unknown code,
     is ignored.
   - **The run event.** It records `contract.billing-run-completed` when it billed or refused something.
     - `invoiced` counts the billed periods.
     - `remaining` counts the due periods of contracts not in `refused` that the run did not bill.
     - The new optional `refused` counts the refusals it recorded. It is left out (null) when none was recorded.
   - **One plan.** The run stays one atomic plan, and simulate equals commit for the plan as composed: simulating the
     same command, with the same `refused`, gives the same events and numbers (C51). There is no new command and no new
     step: refusals take no part of the step budget, and an occurrence still takes at most 52 steps (C46).
   - **Numbers.** Gapless numbers hold trivially, because nothing is drawn for a refused contract.
3. **The refusal record.**
   - **Event.** `contract.billing-refused` {code, period start, period end, billing date, errors} goes on the
     contract's billing stream `contracts.billing/{company}:{code}`. The period is the contract's oldest due, never
     invoiced period: the first one the run would have billed.
   - **Stored errors.** Each error keeps its code, field, rule, args and suggested command name. It drops the message
     and the suggestion's reason, which may name the customer, who can be a person: `customer.blocked` reads
     "Customer {name} is blocked". The member is marked `[NotPersonalData("codes, fields, rules and typed args
     only")]`. Screens show the catalogue's text and next step for the code (#272), filled from the args, in the
     reader's language.
   - **Warning.** The run step carries one warning `contract.period-not-billed` per refused contract (args `contract`,
     `periodStart`, `error` = the first error's code). A person or an agent reading the occurrence's result sees it
     (command warnings, #324).
4. **Only the scheduler fills `refused`.**
   - **At the surfaces.** `refused` is `[ServerFilled]`. It is left out of every generated contract (REST, MCP, UI
     metadata, JSON Schema). The command reader refuses a payload that names it, even as null, with
     `contract.invalid-payload` (`refused`, rule `server-filled`).
   - **In process, as defence in depth.** A non-empty `refused` is accepted only on a command whose id is
     kernel-derived (`DerivedIds.IsReserved`). Only in-process code can submit a reserved id, and every client surface
     refuses one; the scheduler's step ids (`Schedules.StepId`) are such ids. The check is on the id, not the actor,
     because an occurrence runs as the schedule's principal (C28). An occurrence that waits for approval keeps its
     step ids, so the approval runs it too.
   - **Refusals of a bad list.** All of these are refused with `contract.refused-list-scheduler-only` on `refused`:
     - a non-empty `refused` on a client id (rule `refused-list-from-scheduler`);
     - `contractCode` given together with a non-empty `refused` (rule `refused-list-from-scheduler`);
     - two entries for one code, an entry without errors, or more than 50 entries (rule `refused-list-invalid`).
   - **Canonical JSON.** `refused` defaults to null and is left out of the command's canonical JSON while null, so a
     command without it keeps its fingerprint (and its idempotency hash).
   - **Other runs stay atomic.** A run a person or an agent submits, and a run for one contract, stay atomic and
     return a refusal themselves, as today (C66). `contract.bill-period` is unchanged.
5. **Fair use of the 50 periods, a fixed rule.**
   - **The order.** The run takes the due periods of the contracts not in `refused`:
     1. by round: every contract's oldest due period, then every contract's second oldest, and so on. A backlog of one
        contract takes one slot per round (C55);
     2. within a round, by due date, then contract code.

     It stops at 50 billed periods. The selected periods are billed in today's order: due date, contract code, period
     start. C10, C11, C14 and C46 are unchanged.
   - **Why it is not a replaceable rule.** It is not a decision rule in the sense of ADR 0041 ("a choice a business
     could reasonably make differently"). The 50-period cap is a throughput limit of the plan, not a company choice.
     Every due period is billed eventually, in any order; the order only decides which periods wait a day, and the
     round-robin is the fairness guarantee itself. So it stays hard-coded, with no slot, and
     `docs/system/components/Modules.Contracts.md` keeps "Declares: none".
   - **A per-contract cap was considered and rejected.** It leaves slots unused when only one contract has a backlog,
     and it needs a number of its own. Rounds use all 50 slots and still give every contract its oldest period first.
   - **Why the input's simple walk reaches exactly the run's contracts.** Round 1 holds every non-refused contract's
     oldest due period, in order of that period's due date, then code. When it has 50 or more candidates, it fills
     the cap with the first 50 of them, and later rounds take nothing. When it has fewer, every non-refused contract
     is in it, and later rounds add only periods of contracts already in it. Either way, the contracts the run bills
     are the first (at most) 50 non-refused contracts in the walk order. These are exactly the contracts that passed
     the input's simulation before the walk stopped.
6. **The billing date's period is checked once, by the run.**
   - **When.** When any contract is due (to bill or in `refused`), the run first reads the period calendar with
     `reads.Use(Periods.Calendar(company), …)` and asks `Periods.Check(calendar, billingDate, "sales.post-invoice")`.
   - **The refusal.** If the period does not allow it, the run refuses with
     `PeriodRefusals.Of(billingDate, verdict, reads.PeriodOpenerCommand)`, its field rewritten from `postingDate` to
     `billingDate`, before anything else:
     - `period.not-open` (args `date`, and `firstOpen` when there is one);
     - `period.closed` or `period.soft-closed` (args `date`, `from`, `to`, and `firstOpen` when there is one);
     - each with the rule and suggestion `PeriodRefusals` gives.
   - **The outcome.** This is C15 and C31 as written: no contract is recorded as refused, and the occurrence is
     Refused. A run with nothing due is accepted with no event, as before (C8, C67).
7. **The signal: one queue item per contract with an open refusal.**
   - **Where it comes from.** The contracts module adds a queue source (`IQueueSource`, as email does, spec email.md
     E34) over an asynchronous read model of open refusals. `NewDay.Modules.Contracts` gains a project reference to
     `NewDay.Contracts` and a hosted part that registers the source, as `DocumentsServer` registers email's. The read
     model is projected after commit, so the queue shows a new refusal once the projector has run, and tests wait for
     it (C68).
   - **The item.**
     - Id `contract-billing:{code}`.
     - Title `Contract {code} not billed: {first error's en catalogue text, filled from its args}`, with dates in
       ISO form. For example *Contract CT-8 not billed: The customer is blocked.* Titles are English on purpose, as
       email's queue items are.
     - Command: the first error's suggested command, else `contract.update`.
     - Actor `system` "Contract billing"; created at the commit time of the first refusal of the open streak; status
       `waiting`.
   - **The record.** The contract record (`contract`, C39) shows the open refusal: the period, the first billing date
     it was refused on, the latest (the largest billing date of its refusals), and the errors with code, field, rule,
     args and next step.
   - **Open and closed.** A refusal is open from `contract.billing-refused` until one of these:
     - the refused period is invoiced (`contract.period-invoiced` for that contract and period start, by a run or by
       `contract.bill-period`);
     - `contract.update` changes bill-from or the end date so that the refused period is no longer the contract's first
       period to bill (its oldest never-invoiced period from bill-from, within the end date). The refusal is then stale
       and the update records `contract.billing-refusal-cleared` {code, period start} on the billing stream (C64).
   - **Later refusals.** A later refusal of the same contract and period updates the latest date and the errors; it
     stays one item.
   - **The occurrence.** It is Succeeded: its outcome describes the plan, and the problem belongs to the contract.
8. **Races between the pre-check and the commit.**
   - If a contract that passed the pre-check is refused at commit, because state changed in between or because of the
     known limit in decision 1, the whole occurrence is refused as today, with the errors on the schedule. This is rare,
     and the next occurrence pre-checks again (C63).
   - A contract listed in `refused` that would bill at commit, because it was fixed in between, is not billed in that
     occurrence. Its refusal is recorded as listed, and the next run bills it and closes the refusal (C62).

Givens of 9.3–9.5: as in §2 and §5, plus customer **E** "Gamma OÜ" (DOMESTIC, 14 days). Contract **CT-8** "Support"
for E is monthly in advance from 1 Nov, 1 × 100.00 (SERVICES, STANDARD). It was saved while E was not blocked; then
`customer.update` blocked E. The schedule's principal is the person `test-user`, so `customer.blocked` (`customerId`,
rule `customer-not-blocked`, no args) suggests `customer.update`. "Run *d*" means the occurrence of the daily
`contract-billing` schedule (arguments `{}`) on date *d*, with the input built with a kernel.

### 9.2 Signatures

These are for the test author; the names are binding, and the members are listed in order.

- `BillingError(string Code, string? Field, string? Rule, IReadOnlyDictionary<string, string>? Args, string?
  SuggestedCommand)`: a stored typed error without message or reason.
- `ContractRefusal(string Code, IReadOnlyList<BillingError> Errors)`: an entry of `refused`.
- `RunContractBilling(Guid CommandId, DateOnly BillingDate, string? ContractCode = null, [ServerFilled]
  IReadOnlyList<ContractRefusal>? Refused = null)`.
- `[ContractName("contract.billing-refused")] ContractBillingRefused(string Code, DateOnly PeriodStart, DateOnly
  PeriodEnd, DateOnly BillingDate, [NotPersonalData("codes, fields, rules and typed args only")]
  IReadOnlyList<BillingError> Errors) : Event`.
- `[ContractName("contract.billing-refusal-cleared")] ContractBillingRefusalCleared(string Code, DateOnly
  PeriodStart) : Event`.
- `ContractBillingRunCompleted(DateOnly BillingDate, string? ContractCode, int Invoiced, int Remaining, int? Refused =
  null) : Event`. `Refused` is left out of the JSON while null, so stored events read as before.
- `ContractBillingState` gains `ContractOpenRefusal? Refusal`, where `ContractOpenRefusal(DateOnly PeriodStart,
  DateOnly PeriodEnd, DateOnly FirstBillingDate, DateOnly LatestBillingDate, IReadOnlyList<BillingError> Errors)`.
- `ContractView` gains a last member, `ContractBillingProblemView? BillingProblem` ("Billing problem" /
  "Arveldamise probleem"): `ContractBillingProblemView(DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly
  FirstBillingDate, DateOnly LatestBillingDate, IReadOnlyList<ContractBillingErrorView> Errors)`, where
  `ContractBillingErrorView(string Code, string? Field, string? Rule, IReadOnlyDictionary<string, string>? Args,
  string? SuggestedCommand)`. It is null without an open refusal.
- `ContractBillingInput()`, which never pre-checks, and `ContractBillingInput(Func<IKernel> kernel)`. The factory is
  called at the first pre-check, so the input can be registered before the kernel exists. A request with `State`
  null is not pre-checked either.
- Error code `contract.refused-list-scheduler-only` (`ContractErrors.RefusedListSchedulerOnly`), rules
  `refused-list-from-scheduler` and `refused-list-invalid`. Warning code `contract.period-not-billed`
  (`ContractErrors.PeriodNotBilled`).

### 9.3 Pre-check and run

| # | Given | When | Then |
| --- | --- | --- | --- |
| C50 | CT-1; CT-8 (E blocked) | Run 1 Nov | `ContractBillingInput` simulates the single-contract runs of CT-1 (accepted) and CT-8 (refused) and returns `contract.run-billing` {1 Nov, null, refused [CT-8: `customer.blocked`, `customerId`, `customer-not-blocked`, no args, `customer.update`]}. The occurrence is Succeeded with 3 audited steps (the run, CT-1's `sales.post-invoice`, `schedule.record-run`), actor `test-user`. SI-1 for CT-1, exactly as C6. On CT-8's billing stream: `contract.billing-refused` {CT-8, 1 Nov, 30 Nov, billing date 1 Nov, the same errors}. The run carries the warning `contract.period-not-billed` (`contract` CT-8, `periodStart` 2026-11-01, `error` `customer.blocked`). `contract.billing-run-completed` {1 Nov, null, 1, 0, refused 1}. No number for CT-8 |
| C51 | As C50 | Simulate the command C50 committed (the same `refused`, in process) | The same steps, events, warning and number preview SI-1; nothing written, no queue item |
| C52 | CT-1; CT-8 (E blocked); CT-9 "Backup" for D, monthly in advance from 1 Nov, 1 × 20.00 (SERVICES, STANDARD) | Run 1 Nov; then E unblocked; run 2 Nov | 1 Nov: SI-1 for CT-1, SI-2 for CT-9, CT-8 refused; the series has no gap. 2 Nov: SI-3 for CT-8's November, posted 2 Nov, no supply date, VAT date 2 Nov (EE pack); CT-8's refusal is closed |
| C53 | CT-10 "Licences" for E (blocked), monthly in advance from 1 Sep, 10 × 1.11; CT-1 | Run 1 Nov | CT-10 is refused as a whole: none of September, October or November is billed. One `contract.billing-refused` {CT-10, 1 Sep, 30 Sep, billing date 1 Nov, [`customer.blocked` …]}; SI-1 for CT-1; {1 Nov, null, 1, 0, refused 1} |
| C54 | CT-1; CT-5 as in C16, but with the USD rate 0.9 valid only from 2 Nov | Run 1 Nov; read `contract` CT-5 and the queue; run 2 Nov | 1 Nov: SI-1 for CT-1. CT-5 refused with [`currency.no-rate`, `currency`, `rate-valid-on-date`, args {`currency` USD, `date` 2026-11-01}, `currency.set-exchange-rate`]. Queue title exactly *Contract CT-5 not billed: Currency USD has no exchange rate valid on 2026-11-01.*, command `currency.set-exchange-rate`. The record's error reads, in English, *Currency USD has no exchange rate valid on {date}.* with next step *Set an exchange rate of USD valid from {date} or earlier.* ({date} = 1 Nov 2026 in the screen's English date format), and in Estonian exactly *Valuutal USD pole kuupäeval 01.11.2026 kehtivat vahetuskurssi.* with next step *Määra valuutale USD vahetuskurss, mis kehtib kuupäevast 01.11.2026 või varem.* 2 Nov: the pre-check passes; SI-2 for CT-5's November in USD at rate 0.9, posted 2 Nov; the refusal is closed. Nobody acted |
| C55 | Five contracts CT-B1…CT-B5 for C, each 1 × 10.00 monthly in advance from 1 Jan 2026, never billed (January–November due: 55 periods); CT-1 | Run 1 Nov; run 2 Nov | 1 Nov: all six contracts pass the pre-check. The run selects 50 periods in rounds. Round 1 is CT-B1…CT-B5 January and CT-1 November. Rounds 2–9 are February–September of CT-B1…CT-B5. Round 10 has four slots left: CT-B1…CT-B4 October. Billed in due-date order: SI-1…SI-45 January–September (by contract within a month), SI-46…SI-49 CT-B1…CT-B4 October, SI-50 CT-1 November; {1 Nov, null, 50, 6}. Under the old rule CT-1 would have waited, because the 50 oldest are CT-B1…CT-B5 January–October. 2 Nov: SI-51 CT-B5 October, SI-52…SI-56 CT-B1…CT-B5 November; {2 Nov, null, 6, 0} |
| C56 | CT-00 for E (blocked) and the 51 contracts CT-01…CT-51 of C14, all from 1 Nov | Run 1 Nov; run 2 Nov | 1 Nov: the input simulates CT-00 (refused) and CT-01…CT-50 (passed), then stops, because 50 passed. CT-51 is not simulated. SI-1…SI-50 for CT-01…CT-50, CT-00 refused; {1 Nov, null, 50, 1, refused 1}: a refused contract takes no slot. 2 Nov: SI-51 for CT-51, CT-00 refused again; {2 Nov, null, 1, 0, refused 1} |
| C57 | CT-1 and 52 contracts CT-E01…CT-E52 for E (blocked), all from 1 Nov | Run 1 Nov | The walk checks CT-1 (passed), then CT-E01…CT-E50 (refused), and stops: 50 refused. CT-E51 and CT-E52 are not simulated and not listed. The run bills only contracts before CT-E50 in the walk order: SI-1 for CT-1. 50 `contract.billing-refused`; {1 Nov, null, 1, 2, refused 50}. It is not systemic, because CT-1 passed |
| C58 | 12 contracts CT-E01…CT-E12 for E (blocked), nothing else due; then the same with 9 contracts | Run 1 Nov | 12: every checked contract was refused with `customer.blocked`, at least 10 of them. The input returns that error (field `steps[0].arguments`, rule `customer-not-blocked`, args `contracts` 12), and the occurrence is Refused with it. No step runs; nothing written, no refusal recorded, no queue item (a refused occurrence is #740). 9: Succeeded with 9 refusals and 9 queue items |
| C59 | As C50 | Build the input with `new ContractBillingInput()`; with a kernel but a request whose `State` is null | No pre-check: `refused` null, and the run is atomic as today: refused with `customer.blocked` from CT-8's invoice step, nothing written. The occurrence is Refused |

### 9.4 Who fills `refused`, races and the closed period

| # | Given | When | Then |
| --- | --- | --- | --- |
| C60 | As C50 | (a) REST `POST` and MCP `contract_run_billing` naming `refused` (even null). (b) In process, `contract.run-billing` 1 Nov with `refused` [CT-1 …] and a client (version 4) id. (c) The same with a derived id and `contractCode` CT-8. (d) A derived id with two entries for CT-8, or one entry with no errors, or 51 entries. (e) A client run with no `refused`. (f) A schedule saved with arguments `{"refused":[…]}`, and one with `{"contractCode":"CT-8","refused":[…]}` | (a) `contract.invalid-payload` (`refused`, rule `server-filled`); the generated contracts have no `refused`. (b) and (c) `contract.refused-list-scheduler-only` (`refused`, rule `refused-list-from-scheduler`). (d) The same code with rule `refused-list-invalid`. Nothing is written in (a)–(d). (e) Atomic as today: refused with `customer.blocked` (`customerId`) from CT-8's invoice step, no refusal recorded. (f) Both schedules are saved: what the scheduled input fills may be given. At each occurrence the input overwrites `refused`: the first with the pre-check's list (as C50 shows), the second with null, so its run is atomic as C66 |
| C61 | CT-1 | Run 1 Nov, nobody refused | The command has `refused` null and its canonical JSON has no `refused` member, so a command without it keeps the fingerprint it had before #304; {1 Nov, null, 1, 0} with no `refused` member, as C28 |
| C62 | CT-1; CT-8 (E blocked) | Run 1 Nov: the pre-check lists CT-8; E is unblocked after the pre-check and before the commit | CT-8 is not billed in this occurrence. Its refusal is recorded as listed, and the occurrence is Succeeded with SI-1 for CT-1. Run 2 Nov: SI-2 for CT-8; the refusal is closed |
| C63 | CT-1; CT-8 (E not blocked) | Run 1 Nov: E is blocked after the pre-check passed CT-8 and before the commit | The plan is refused at CT-8's invoice step with `customer.blocked`, as today. The occurrence is Refused with that error; nothing is billed or recorded for any contract. Run 2 Nov: the pre-check lists CT-8; SI-1 for CT-1, posted 2 Nov, and CT-8's refusal is recorded |
| C64 | C50 done | `contract.update` CT-8 description only; then bill-from 1 Dec | The description change keeps the refusal open. The bill-from change saves version 3 and records `contract.billing-refusal-cleared` {CT-8, 1 Nov}, because 1 Nov is no longer CT-8's first period to bill; the queue item is gone. While E stays blocked, the 1 Dec run refuses December: a new open refusal and a new item |
| C65 | As C50, with two schedule workers | Both run the 1 Nov occurrence at the same moment | One plan commits: one SI-1 and one `contract.billing-refused`. The other worker's plan returns the stored result (duplicate), or, if its pre-check came out differently, is refused `kernel.command-id-reused`. Either way it writes and records nothing; one queue item |
| C66 | As C50 | `contract.run-billing` 1 Nov for CT-8 only (person or schedule); `contract.bill-period` CT-8 from 1 Nov | Not pre-checked; refused with `customer.blocked` (`customerId`) as today: nothing written, no refusal recorded, no queue item |
| C67 | CT-1; CT-8 (E blocked); November closed | Run 1 Nov; November soft-closed allowing `sales.post-invoice`, run 1 Nov; CT-1 billed for November and CT-8 with nothing due (bill-from 1 Dec), then November closed, run 2 Nov | Closed: the input reads the period and simulates nothing (`refused` null). The run refuses with `period.closed` on `billingDate` (args `date` 2026-11-01, `from` 2026-11-01, `to` 2026-11-30, plus `firstOpen` when there is one), from its own check, before anything else. No refusal recorded, no number, and the occurrence is Refused (C15, C31). Soft-closed: as C50. Nothing due: accepted with no event (C8) |

### 9.5 The signal

| # | Given | When | Then |
| --- | --- | --- | --- |
| C68 | C50 done, and the read-model projector has run | `GET /queue` (and MCP `get_queue`) as `test-user`; read `contract` CT-8 | One item, `contract-billing:CT-8`: title *Contract CT-8 not billed: The customer is blocked.*, command `customer.update`, actor `system` "Contract billing", created at C50's commit time, status `waiting`. No item for CT-1. `BillingProblem` on the record: 1–30 Nov, first and latest billing date 1 Nov, the error with code, field, rule, no args, and next step (en and et from the catalogue) |
| C69 | C50 done | E unblocked; `contract.bill-period` CT-8 from 1 Nov, billing date 1 Nov | SI-2 for CT-8. CT-8's ledger has no open refusal, `BillingProblem` is null, and, once projected, the queue item is gone, with no other command |
| C70 | CT-8 (E blocked) and the daily schedule | Runs 1, 2 and 3 Nov | Each is Succeeded and records one `contract.billing-refused` for CT-8: period 1 Nov, billing dates 1, 2 and 3 Nov. Still one queue item, created at the first refusal. The latest billing date is 3 Nov, the largest. CT-8 never draws a number |

### 9.6 Changes to approved text

Each needs `villem-approved` with this section:

- **Model, "Billing".**
  - The amendment note on the selection and on `refused`.
  - The run event is now also recorded when a run only refused something (it was "when it billed something"), and it
    gains the optional member `refused`.
- **Model, "Scheduled", and open questions 3 and 4.** Amendment notes.
- **C32.** Its result as written is unchanged: a contract-code schedule, or an input without a kernel, leaves
  `refused` null. With arguments `{}` and a kernel the input now simulates through the kernel, so "no I/O" holds only
  for those cases.
- **C37.** The shipped command contract of `contract.run-billing` is unchanged (`refused` is server-filled). New are
  the events `contract.billing-refused` and `contract.billing-refusal-cleared`, and the optional `refused` of
  `contract.billing-run-completed`.
- **C15 and C31.** The outcome as written is unchanged (`period.closed`, nothing billed, no number). The refusal now
  comes from the run's own check, on `billingDate`, not from a `sales.post-invoice` step on `postingDate`. Approved
  tests that assert the field `postingDate`, or that `sales.post-invoice` was the refusing step, change with it.
- **No other scenario changes.** C10, C11, C14, C28 and C46 keep their numbers, events and steps. The selected periods
  post in today's order, refusals add no step, and the run event has no `refused` member when nothing was refused.
- **Other documents.**
  - ADR 0021, Consequences: the follow-up named there is now #742, not #304 (changed in this PR).
  - With the implementation: `docs/system/components/Modules.Contracts.md` (the input's pre-check, `refused`, the
    queue source, and "Declares: none", which stays true), and `docs/system/components/Server.md` line 72. That
    line says the `ContractBillingInput` row is "always; the billing date is the occurrence's date (C32)". It becomes:
    registered with a kernel factory; it pre-checks a run over all contracts and fills `refused`.
  - `docs/specs/command-warnings.md` §8: the `ShippedWarnings` row of `contract.period-not-billed` (added with the
    implementation, PR #747).
- **Delivered later.** The record-text parts of C54 and C68 (the web app showing the catalogue's text and next step
  for each error of `BillingProblem`) are delivered by #748; #304 returns the refusal's data on the record.

**Labels and texts (en / et).**

- Member `refused`: "Refused contracts" / "Keeldutud lepingud".
- Event `contract.billing-refused`: "Contract billing refused" / "Lepingu arveldamisest keelduti".
- Event `contract.billing-refusal-cleared`: "Contract billing problem cleared" / "Lepingu arveldamise probleem
  kõrvaldatud".
- Warning `contract.period-not-billed`:
  - text: "Contract {contract} was not billed for the period from {periodStart:date}." / "Lepingut {contract} ei
    arveldatud perioodi eest alates {periodStart:date}.";
  - next step: "Fix what the error names; the next billing run bills the period." / "Paranda vea põhjus; järgmine
    arveldus arveldab perioodi.".
- Error `contract.refused-list-scheduler-only`: "Only the scheduler can list contracts to leave out of a billing
  run." / "Arveldusest välja jäetavaid lepinguid saab loetleda ainult ajastaja.".

**Invariants added (property-tested).**

- **The pre-check property.** For random sets of contracts with random refusals (blocked customers, missing rates),
  and no state change between prepare and commit:
  - the occurrence is never Refused for a contract-level error, except in the systemic case of decision 1.6;
  - every contract that is billed or listed in `refused` was simulated by the input;
  - every contract that is not billed and not listed counts in `remaining`.
- Invoice numbers stay gapless whichever contracts are listed in `refused`.
- A run bills no period of a contract in `refused`, and records exactly one `contract.billing-refused` for each listed
  contract that has a due period.
- With the same `refused`, the billed contracts' events, lines and numbers are the same as for a run in which the
  refused contracts are not due, as long as everything due fits under the cap.
- A contract has exactly one queue item while it has an open refusal (once projected), and none otherwise.
- Simulate equals execute for the composed command, refusals and warnings included. "Never billed twice" and "one
  mark per invoice" hold as before.
