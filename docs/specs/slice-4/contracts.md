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
  in the queue. Every run stays one atomic plan.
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
| C32 | — | `ContractBillingInput` for an occurrence on 1 Nov with arguments `{"contractCode":"CT-1"}` (or a stale billing date); with another command | `contract.run-billing` {billing date 1 Nov, CT-1}, no errors, no I/O; `schedule.invalid-arguments`. *Amended by §9 (#304):* `refused` is empty here (a run for one contract is not pre-checked); with arguments `{}` the input pre-checks and fills it (C50) |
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
| C37 | The command records | Build | The module handles exactly `contract.create`, `contract.update`, `contract.index-prices`, `contract.run-billing`, `contract.bill-period`; each with en and et labels on the command and every field (nested lines too); in the shipped contracts (REST, MCP, UI metadata) with module `contracts`; the server ships the module after sales; CI fails if `contracts/` drifts. *Amended by §9 (#304):* `contract.run-billing` gains the member `refused` (filled by the scheduled input), and the module records `contract.billing-refused` and `contract.billing-refusal-cleared` |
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

**Status.** Draft by the orchestrator's spec agent, 13 Dec 2026, revised the same day on the orchestrator's decision
(no kernel change), for Villem's approval (`villem-approved`). It changes approved text of this spec, listed in 9.5.
**Issue.** #304, from the review of #77.

**Problem.** A run over all contracts is one atomic plan (open question 3). One contract whose invoice is refused
stops every daily occurrence until someone fixes it, for example a customer blocked since the contract was saved, a
missing exchange rate or tax rate, or a posting setup that was removed. The only signal is a Refused occurrence on the
schedule. The run also takes the 50 periods due longest ago, so a large backlog uses every slot for days while
current contracts wait.

### 9.1 Decisions

1. **The scheduled input pre-checks; the run skips what it was told is refused.** No kernel change.
   - `ContractBillingInput.PrepareAsync` is outside the deterministic core and may do I/O. For a run over all
     contracts it reads the due contracts and walks them in the fair-use order (decision 5).
   - For each contract it meets, it simulates `contract.run-billing` (billing date, that contract code), the existing
     single-contract run, in the occurrence's context (the schedule's principal).
   - A contract whose simulation is refused goes into the new member `refused` of `RunContractBilling`:
     `IReadOnlyList<ContractRefusal>`, where `ContractRefusal` is (code, errors) and the errors are stripped
     (decision 3). A refused contract takes no slot.
   - The walk stops once the passed contracts fill the 50-period cap. Contracts after that point are neither simulated
     nor listed; they are `remaining`.
   - The module declares `refused` as a filled member next to `billingDate`
     (`ScheduledInput<RunContractBilling>(BillingDate, Refused)`). The input always sets it, so a schedule's arguments
     cannot preset it (as with the billing date, open question 12).
   - A simulation refused with a `policy.*` code is not listed: it is about the plan, not the contract, and the
     occurrence meets it as today. A period refusal for the billing date is caught by the run itself first (decision 6).
   - With a contract code the input does not pre-check, and `refused` stays empty (decision 4).
   - `ServerApp` passes the kernel to the input so it can simulate. That is one simulation per contract the walk meets,
     once a day.
2. **The run handler.**
   - It selects the due periods of the contracts that are not in `refused`, with fair use and the 50-period cap counted
     over billed periods only, and bills them as today.
   - For each entry in `refused` whose contract has a due, never-invoiced period, it emits `contract.billing-refused`
     itself (decision 3). An entry for a contract with nothing due, or an unknown code, is ignored.
   - It records `contract.billing-run-completed` when it billed or refused something. `invoiced` counts the billed
     periods. `remaining` counts the due periods of contracts not in `refused` that the cap left out.
   - The run stays one atomic plan, and simulate equals commit for the plan as composed: simulating the same command,
     with the same `refused`, gives the same events and numbers (C51). No new command and no new step: refusals take
     no part of the step budget, so an occurrence still takes at most 52 steps (C46).
   - Gapless numbers hold trivially, because nothing is drawn for a refused contract.
3. **The refusal record.**
   - `contract.billing-refused` {code, period start, period end, billing date, errors} goes on the contract's billing
     stream `contracts.billing/{company}:{code}`. The period is the contract's oldest due period that was never
     invoiced: the first one the run would have billed.
   - Each error keeps its code, field, rule and suggested command name, but not its message or args. Those may name the
     customer, who can be a person, for example `customer.blocked` reads "Customer {name} is blocked". Screens show the
     catalogue's text and next step for the code (#272), in the reader's language.
   - The run step carries one warning `contract.period-not-billed` per refused contract (args `contract`,
     `periodStart`, `error` = the first error's code). A person or an agent reading the occurrence's result sees it
     (command warnings, #324).
4. **Who may fill `refused`.** Only the scheduler.
   - A run with a non-empty `refused` is refused with `contract.refused-list-scheduler-only` (`refused`, rule
     `refused-list-from-scheduler`) unless its command id is a kernel-derived id (`DerivedIds.IsReserved`). Of all
     submitted commands, only the scheduler's steps have such ids (`Schedules.StepId`); clients cannot send them.
   - The check is on the id, not the actor, because an occurrence runs as the schedule's principal (C28), not as the
     scheduler's system actor. An occurrence that waits for approval keeps its step ids, so the approval runs it too.
   - A run submitted by a person or an agent (always with an empty `refused`) and a run for one contract stay atomic,
     and return a refusal themselves, as today (C63). `contract.bill-period` is unchanged.
5. **Fair use of the 50 periods.** The run, and the input's walk, take the due periods of the contracts not in
   `refused` in this order:
   1. by round: every contract's oldest due period, then every contract's second oldest, and so on. A backlog of one
      contract takes one slot per round (C55);
   2. within a round, by due date, then contract code.

   They stop at 50 billed periods. The selected periods are billed in today's order: due date, contract code, period
   start. C10, C11, C14 and C46 are unchanged. A per-contract cap was considered and rejected: it leaves slots unused
   when only one contract has a backlog, and it needs a number of its own. Rounds use all 50 slots and still give
   every contract its oldest period first.
6. **The billing date's period is checked once, by the run.** When any contract is due (to bill or in `refused`), the
   run first checks that the billing date's accounting period allows `sales.post-invoice` (`Periods.Check`). If not,
   it refuses with the kernel's period refusal (`period.closed` for a closed period) on `billingDate`, before
   anything else. That outcome is C15 and C31 as written: no contract is recorded as refused and the occurrence is
   Refused. A run with nothing due is accepted with no event, as before (C8, C64).
7. **The signal: one queue item per contract with an open refusal.** The contracts module adds a queue source
   (`IQueueSource`, as email does, spec email.md E34) over a read model of open refusals.
   - **The item.** Id `contract-billing:{code}`; title `Contract {code} not billed: {en text of the first error's code}`
     (for example *Contract CT-8 not billed: The customer is blocked.*); command = the first error's suggested command,
     else `contract.update`; actor `system` "Contract billing"; created at the commit time of the first refusal of the
     open streak; status `waiting`.
   - **The record.** The contract record (`contract`, C39) shows the open refusal: the period, the first and the latest
     billing date it was refused on, and the errors with code, field, rule and next step.
   - **Open and closed.** A refusal is open from `contract.billing-refused` until one of these:
     - the refused period is invoiced (`contract.period-invoiced` for that contract and period start, by a run or by
       `contract.bill-period`);
     - `contract.update` changes bill-from or the end date so that the refused period is no longer billed. It then also
       records `contract.billing-refusal-cleared` {code, period start} on the billing stream (C60).
   - A later refusal of the same contract updates the item's latest date and errors; it stays one item.
   - The occurrence is Succeeded: its outcome describes the plan, and the problem belongs to the contract.
8. **Races between the pre-check and the commit.**
   - If a contract that passed the pre-check is refused at commit, because state changed in between, the whole
     occurrence is refused as today, with the errors on the schedule. This is rare, and the next occurrence pre-checks
     again (C61).
   - A contract listed in `refused` that would bill at commit, because it was fixed in between, is not billed in that
     occurrence. Its refusal is recorded as listed, and the next run bills it and closes the refusal (C62).
9. **Unchanged and out of scope.**
   - ADR 0021's directory hot spot, and an index of active contracts by next due date, are out of scope. This design
     reads the same directory and ledgers as today (the input reads them as well).
   - A queue item for a refused occurrence of any schedule is a separate issue (orchestrator).
   - Leaving full error messages out of `schedule.run-recorded` is a separate issue (orchestrator).

Givens of 9.2–9.4: as in §2 and §5, plus customer **E** "Gamma OÜ" (DOMESTIC, 14 days). Contract **CT-8** "Support"
for E is monthly in advance from 1 Nov, 1 × 100.00 (SERVICES, STANDARD). It was saved while E was not blocked; then
`customer.update` blocked E. The schedule's principal is the person `test-user`, so `customer.blocked` (`customerId`,
rule `customer-not-blocked`) suggests `customer.update`. "Run *d*" means the occurrence of the daily
`contract-billing` schedule (arguments `{}`) on date *d*.

### 9.2 Pre-check and run

| # | Given | When | Then |
| --- | --- | --- | --- |
| C50 | CT-1; CT-8 (E blocked) | Run 1 Nov | `ContractBillingInput` simulates the single-contract runs of CT-1 (accepted) and CT-8 (refused) and returns `contract.run-billing` {1 Nov, null, refused [CT-8: `customer.blocked`, `customerId`, `customer-not-blocked`, `customer.update`]}. The occurrence is Succeeded with 3 audited steps (the run, CT-1's `sales.post-invoice`, `schedule.record-run`), actor `test-user`. SI-1 for CT-1, exactly as C6. On CT-8's billing stream: `contract.billing-refused` {CT-8, 1 Nov, 30 Nov, billing date 1 Nov, the same errors}. The run carries the warning `contract.period-not-billed` (`contract` CT-8, `periodStart` 2026-11-01, `error` `customer.blocked`). `contract.billing-run-completed` {1 Nov, null, 1, 0}. No number for CT-8 |
| C51 | As C50 | Simulate the command C50 committed (the same `refused`) | The same steps, events, warning and number preview SI-1; nothing written, no queue item |
| C52 | CT-1; CT-8 (E blocked); CT-9 "Backup" for D, monthly in advance from 1 Nov, 1 × 20.00 (SERVICES, STANDARD) | Run 1 Nov; then E unblocked; run 2 Nov | 1 Nov: SI-1 for CT-1, SI-2 for CT-9, CT-8 refused; the series has no gap. 2 Nov: SI-3 for CT-8's November, posted 2 Nov, no supply date, VAT date 2 Nov (EE pack); CT-8's refusal is closed |
| C53 | CT-10 "Licences" for E (blocked), monthly in advance from 1 Sep, 10 × 1.11; CT-1 | Run 1 Nov | CT-10 is refused as a whole: none of September, October or November is billed. One `contract.billing-refused` {CT-10, 1 Sep, 30 Sep, billing date 1 Nov, [`customer.blocked` …]}; SI-1 for CT-1; {1 Nov, null, 1, 0} |
| C54 | CT-1; CT-5 as in C16, but with the USD rate 0.9 valid only from 2 Nov | Run 1 Nov; run 2 Nov | 1 Nov: SI-1 for CT-1. CT-5 is refused with `currency.no-rate` (rule `rate-valid-on-date`, the field `sales.post-invoice` gives) suggesting `currency.set-exchange-rate`. 2 Nov: the pre-check passes; SI-2 for CT-5's November in USD at rate 0.9, posted 2 Nov; the refusal is closed. Nobody acted |
| C55 | Five contracts CT-B1…CT-B5 for C, each 1 × 10.00 monthly in advance from 1 Jan 2026, never billed (January–November due: 55 periods); CT-1 | Run 1 Nov; run 2 Nov | 1 Nov selects 50 periods in rounds. Round 1 is CT-B1…CT-B5 January and CT-1 November. Rounds 2–9 are February–September of CT-B1…CT-B5. Round 10 has four slots left: CT-B1…CT-B4 October. Billed in due-date order: SI-1…SI-45 January–September (by contract within a month), SI-46…SI-49 CT-B1…CT-B4 October, SI-50 CT-1 November; {1 Nov, null, 50, 6}. Under the old rule CT-1 would have waited, because the 50 oldest are CT-B1…CT-B5 January–October. 2 Nov: SI-51 CT-B5 October, SI-52…SI-56 CT-B1…CT-B5 November; {2 Nov, null, 6, 0} |
| C56 | CT-00 for E (blocked) and the 51 contracts CT-01…CT-51 of C14, all from 1 Nov | Run 1 Nov; run 2 Nov | 1 Nov: the input simulates CT-00 (refused) and CT-01…CT-50 (accepted), then stops: the cap is full. CT-51 is not simulated. SI-1…SI-50 for CT-01…CT-50, CT-00 refused; {1 Nov, null, 50, 1}. A refused contract takes no slot. 2 Nov: SI-51 for CT-51, CT-00 refused again; {2 Nov, null, 1, 0} |
| C57 | 50 contracts CT-E01…CT-E50 for E (blocked), due 1 Nov | Run 1 Nov | Succeeded with 2 audited steps (the run and `schedule.record-run`), 50 `contract.billing-refused` and 50 warnings; {1 Nov, null, 0, 0}; no number |

### 9.3 Who fills `refused`, races and the closed period

| # | Given | When | Then |
| --- | --- | --- | --- |
| C58 | As C50 | `contract.run-billing` 1 Nov with `refused` [CT-1 …] submitted by `test-user` (a client id); the same with an empty `refused`; a schedule saved with arguments `{"refused":[…]}` | `contract.refused-list-scheduler-only` (`refused`), nothing written. With an empty `refused`, the run is atomic as today: refused with `customer.blocked` (`customerId`) from CT-8's invoice step, nothing written, no refusal recorded. The saved schedule's `refused` is overwritten by the input, as C50 shows |
| C59 | CT-1; CT-8 (E blocked) | Run 1 Nov (pre-check lists CT-8); E is unblocked after the pre-check and before the commit | CT-8 is not billed in this occurrence: its refusal is recorded as listed and the occurrence is Succeeded with SI-1 for CT-1. Run 2 Nov: SI-2 for CT-8; the refusal is closed |
| C60 | C50 done | `contract.update` CT-8 description only; then bill-from 1 Dec | The description change keeps the refusal open. The bill-from change saves version 3 and records `contract.billing-refusal-cleared` {CT-8, 1 Nov}, and the queue item is gone. While E stays blocked, the 1 Dec run refuses December: a new open refusal and a new item |
| C61 | CT-1; CT-8 (E not blocked) | Run 1 Nov; E is blocked after the pre-check passed CT-8 and before the commit | The plan is refused at CT-8's invoice step with `customer.blocked`, as today. The occurrence is Refused with that error, and nothing is billed or recorded for any contract. Run 2 Nov: the pre-check lists CT-8; CT-1 is billed (SI-1, posted 2 Nov) and CT-8's refusal is recorded |
| C62 | As C50, with two schedule workers | Both run the 1 Nov occurrence at the same moment | One plan commits: one SI-1 and one `contract.billing-refused`. The other worker's plan returns the stored result (duplicate), or, if its pre-check came out differently, is refused `kernel.command-id-reused`. Either way it writes and records nothing; one queue item |
| C63 | As C50 | `contract.run-billing` 1 Nov for CT-8 only (person or schedule); `contract.bill-period` CT-8 from 1 Nov | Not pre-checked; refused with `customer.blocked` (`customerId`) as today: nothing written, no refusal recorded, no queue item |
| C64 | CT-1; CT-8 (E blocked); November closed | Run 1 Nov; November soft-closed allowing `sales.post-invoice`, run 1 Nov; CT-1 billed for November and CT-8 with nothing due (bill-from 1 Dec), then November closed, run 2 Nov | Refused with `period.closed` on `billingDate`, from the run's own check, before anything else: no refusal recorded for CT-8, no number; the occurrence is Refused (C15, C31). Soft-closed: as C50. Nothing due: accepted with no event (C8) |

### 9.4 The signal

| # | Given | When | Then |
| --- | --- | --- | --- |
| C65 | C50 done | `GET /queue` (and MCP `get_queue`) as `test-user`; read `contract` CT-8 | One item, `contract-billing:CT-8`: title *Contract CT-8 not billed: The customer is blocked.*, command `customer.update`, actor `system` "Contract billing", created at C50's commit time, status `waiting`. No item for CT-1. The record shows the open refusal: 1–30 Nov, refused on 1 Nov (first and latest), the error with code, field, rule and next step (en and et from the catalogue) |
| C66 | C50 done | E unblocked; `contract.bill-period` CT-8 from 1 Nov, billing date 1 Nov | SI-2 for CT-8. CT-8's ledger has no open refusal and the queue item is gone, with no other command |
| C67 | CT-8 (E blocked) and the daily schedule | Runs 1, 2 and 3 Nov | Each is Succeeded and records one `contract.billing-refused` for CT-8: period 1 Nov, billing dates 1, 2 and 3 Nov. Still one queue item, created at the first refusal, with 3 Nov as the latest date. CT-8 never draws a number |

### 9.5 Changes to approved text

Each needs `villem-approved` with this section:

- **Model, "Billing" and "Scheduled"**: amendment notes on the selection, the `refused` member and the input's
  pre-check.
- **Open questions 3 and 4**: amendment notes.
- **C32**: `refused` is empty for a contract-code schedule (its result is unchanged). With arguments `{}` the input now
  simulates through the kernel, so "no I/O" holds only for a run for one contract.
- **C37**: `contract.run-billing` gains the member `refused`, and the module records two new events.
- **C15 and C31**: the outcome as written is unchanged (`period.closed`, nothing billed, no number). The refusal now
  comes from the run's own check (decision 6), not from a `sales.post-invoice` step. An approved test that asserts
  which step refused, or the field, changes with it.
- **No other scenario changes.** C10, C11, C14 and C46 keep their numbers and steps, because the selected periods
  post in today's order and refusals add no step. No other spec changes. In the system docs, update
  `docs/system/components/Contracts.md` with the implementation.

**Labels and texts (en / et).**

- Member `refused`: "Refused contracts" / "Keeldutud lepingud".
- `contract.billing-refused`: "Contract billing refused" / "Lepingu arveldamisest keelduti".
- `contract.billing-refusal-cleared`: "Contract billing problem cleared" / "Lepingu arveldamise probleem kõrvaldatud".
- Warning `contract.period-not-billed`:
  - text: "Contract {contract} was not billed for the period from {periodStart}." / "Lepingut {contract} ei
    arveldatud perioodi eest alates {periodStart}.";
  - next step: "Fix what the error names; the next billing run bills the period." / "Paranda vea põhjus; järgmine
    arveldus arveldab perioodi.".
- Error `contract.refused-list-scheduler-only`: "Only the scheduler can list contracts to leave out of a billing
  run." / "Arveldusest välja jäetavaid lepinguid saab loetleda ainult ajastaja.".

**Invariants added (property-tested).**

- Invoice numbers stay gapless whichever contracts are listed in `refused`.
- A run bills no period of a contract in `refused`, and records exactly one `contract.billing-refused` for each listed
  contract that has a due period.
- With the same `refused`, the billed contracts' events, lines and numbers are the same as for a run in which the
  refused contracts are not due, as long as everything due fits under the cap.
- A contract has exactly one queue item while it has an open refusal, and none otherwise.
- Simulate equals execute for the composed command, refusals and warnings included. "Never billed twice" and "one
  mark per invoice" hold as before.
