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
  for lack of work). Credited periods are never billed by a run. *Amended by §9 (#304):* a run over all contracts
  chooses its 50 periods round by round per contract (§9 decision 7), still bills them in the order above, and
  isolates a refused invoice: the other contracts bill, and the refused contract is recorded and shown in the queue. A
  run for one contract stays atomic.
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
  to the occurrence's date in the schedule's time zone (it does no I/O). The plan runs as the schedule's principal (#194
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
| C32 | — | `ContractBillingInput` for an occurrence on 1 Nov with arguments `{"contractCode":"CT-1"}` (or a stale billing date); with another command | `contract.run-billing` {billing date 1 Nov, CT-1}, no errors, no I/O; `schedule.invalid-arguments` |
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
| C37 | The command records | Build | The module handles exactly `contract.create`, `contract.update`, `contract.index-prices`, `contract.run-billing`, `contract.bill-period`; each with en and et labels on the command and every field (nested lines too); in the shipped contracts (REST, MCP, UI metadata) with module `contracts`; the server ships the module after sales; CI fails if `contracts/` drifts. *Amended by §9 (#304):* the module also handles the internal `contract.record-billing-refusal` (on no surface) and records `contract.billing-refused` and `contract.billing-refusal-cleared` |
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
   refused occurrences, are a follow-up issue (orchestrator, 2 Dec). *Superseded by §9 (#304) for a run over all
   contracts:* a refused invoice is taken out of the plan and recorded against its contract, and the rest commits.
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

**Status.** Draft by the orchestrator's spec agent, 13 Dec 2026, for Villem's approval (`villem-approved`): it changes
approved text of this spec (listed in 9.6) and, with the kernel increment, decision 9 of
`docs/specs/reactor-follow-up-policy.md`. **Issue.** #304, from the review of #77.

**Problem.** A run over all contracts is one atomic plan (open question 3). One contract whose invoice is refused
stops every daily occurrence until someone fixes it, for example a customer blocked since the contract was saved, an
exchange rate or tax rate missing, or a posting setup removed. The only signal is a Refused occurrence on the
schedule. The run also takes the 50 periods that have been due longest, so a large backlog uses every slot for days
while current contracts wait.

### 9.1 Decisions

1. **Skip and report inside the run, not one plan per contract.** A run over all contracts stays one plan per
   occurrence. An invoice that is refused is taken out of the plan and recorded as a refusal of its contract, and the
   rest commits. The reasons:
   - *Atomicity.* The occurrence stays one transaction: invoices, their marks, refusals and `schedule.record-run`
     commit together or not at all, and an invoice still commits with its mark (open question 2). One plan per contract
     would make an occurrence many transactions that can partly commit. The schedule would need a new partial outcome,
     and the occurrence would no longer be one audited plan (C28).
   - *Simulate equals commit.* The simulation of a run shows exactly what the run commits, refusals included (C51).
     Per-contract plans can only be simulated one at a time. A run that a person or an agent submits directly would
     still be one atomic plan with today's problem.
   - *Scheduled input rules.* `ContractBillingInput` stays as it is (C32: the occurrence's date, no I/O). Per-contract
     plans would need the scheduler to submit several plans per occurrence, and the input to read the directory to
     decide which contracts are due. That is a business decision taken outside the handler.
   - *Idempotent retries.* A retried or re-ticked occurrence is one derived plan id. It returns the stored result or
     decides the whole plan again; nothing is left half done (C62).
   - *Gapless numbers.* Numbers are drawn inside the plan and committed with it. The number of a refused invoice is
     released, and the next invoice of the run takes it (C52, C69). Per-contract plans would also keep numbers
     gapless, so this does not decide the choice.
   - *Why the run cannot check first.* Sales refuses for reasons contracts cannot list without copying sales: a blocked
     customer, tax and exchange rates, posting setup, number series, policies and partner validators. A pre-check that
     misses one stops the run again. The refusal must come from the real `sales.post-invoice` step, so the kernel gets
     one new capability, the isolated follow-up (decision 2).
2. **Kernel: an isolated follow-up** (9.5). A sync reactor may return a follow-up as *isolated*, together with a
   fallback command. If the follow-up, or any of its own follow-ups, is refused with a typed error, the kernel drops
   everything that subtree decided: events, journal lines, records, drawn numbers, list entries and policy facts. It
   then decides the fallback in its place, with the refusal's errors, and the plan goes on.
   - Only a step's own refusals are isolated: its handler, defaulters, validators, contributors, posting and period
     checks, and number series.
   - A refusal of the plan never is: authorization and scopes (C30), the step budget (C47), step-up and needs-a-person,
     a policy refusal or approval of a follow-up (reactor-follow-up-policy decisions 7 and 9), a refused fallback, a
     concurrency conflict (the plan reruns) and exceptions.
   - The dropped steps' reads stay in the plan's read set, so a change committed meanwhile to what refused a step
     reruns the plan (C63).
   - Dropped steps are not audited and do not count toward the step budget. The fallback takes the follow-up's place,
     so a run of 50 periods still takes at most 52 steps (C67).
   - Simulation runs the same path.
3. **Only a run over all contracts isolates.** A run for one contract (`contractCode` given) and `contract.bill-period`
   are a request about one contract. They stay atomic and return the refusal itself, as today (C64).
4. **The refusal record.** The fallback is the internal command `contract.record-billing-refusal` (on no surface, ids
   derived like the invoice step's). It records `contract.billing-refused` {code, period start, period end, billing
   date, errors} on the contract's billing stream `contracts.billing/{company}:{code}`.
   - Each error keeps its code, field, rule and suggested command name, but not its message or args. Those may name
     the customer, who can be a person, for example `customer.blocked` reads "Customer {name} is blocked". Screens show
     the catalogue's text and next step for the code (#272), in the reader's language.
   - The step is accepted with the warning `contract.period-not-billed` (args `contract`, `periodStart`, `error` = the
     first error's code), so a person or an agent who runs billing sees it in the result (command warnings, #324).
5. **A contract's periods bill oldest first; a refusal stops that contract for the run.** When one period's invoice is
   refused, the contract's later periods selected in the same run are not billed either. Billing them would put them
   out of order, and they would most likely fail for the same reason. Earlier periods that were billed stay billed. A
   run records one `contract.billing-refused` per contract, for the first refused period. For the implementer,
   non-normative: for example, the module's contributor refuses the request of a later period when an earlier period
   of the contract was refused in the same run, and that period's fallback records nothing.
6. **The billing date's period is checked once, by the run.** Once the run has selected at least one period, it checks
   that the billing date's accounting period allows `sales.post-invoice` (`Periods.Check`). If not, the run refuses
   with the kernel's period refusal (`period.closed` for a closed period) on `billingDate`, before any invoice. This
   keeps C15 and C31: a closed period refuses the run, not each contract. A run with nothing due is accepted with no
   event as before, whatever the period (C8, C65). Other setup errors that hit every contract, such as the SI series
   removed, refuse the contracts one by one. Each contract gets its own refusal and queue item, and the occurrence
   succeeds (open question 2 of 9.7).
7. **Fair use of the 50 periods.** Which periods a run bills is decided apart from the order it posts them in. The
   run selects at most 50 of the due periods, in this order:
   1. contracts without an open refusal (decision 8) come before contracts with one. Among the latter, the contract
      whose latest refusal is oldest goes first. Contracts refused every day therefore take turns and never take a slot
      a healthy contract needs (C56, C57);
   2. then by round: every contract's oldest due period, then every contract's second oldest, and so on. A backlog of
      one contract takes one slot per round (C55);
   3. within a round, by due date, then contract code.

   The selected periods are billed in today's order: due date, contract code, period start. C10, C11, C14 and C46 are
   unchanged. `remaining` still counts the due periods not selected. A per-contract cap was considered and rejected: it
   leaves slots unused when only one contract has a backlog, and it needs a number of its own. Rounds use all 50 slots
   and still give every contract its oldest period first.
8. **The signal: one queue item per contract with an open refusal.** The contracts module adds a queue source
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
       records `contract.billing-refusal-cleared` {code, period start} on the billing stream (C61).
   - A later refusal of the same contract updates the item's latest date and errors; it stays one item.
   - The scheduled occurrence is Succeeded: its outcome describes the plan, and the problem belongs to the contract.
9. **Unchanged and out of scope.**
   - The run's `contract.billing-run-completed` keeps its fields. `invoiced` now counts the periods the run sent to
     invoicing; the refused ones are in `contract.billing-refused`. Renaming the field would change events stored in
     the live company.
   - ADR 0021's directory hot spot, and an index of active contracts by next due date, are out of scope. This design
     reads the same directory and ledgers as today: the open refusal is part of the ledger the run already reads.
   - A queue item for a refused occurrence of any schedule is open question 3 of 9.7.

Givens of 9.2–9.4: as in §2 and §5, plus customer **E** "Gamma OÜ" (DOMESTIC, 14 days). Contract **CT-8** "Support"
for E is monthly in advance from 1 Nov, 1 × 100.00 (SERVICES, STANDARD). It was saved while E was not blocked; then
`customer.update` blocked E. Commands are run by the person `test-user`, so `customer.blocked` (`customerId`, rule
`customer-not-blocked`) suggests `customer.update`.

### 9.2 Isolation

| # | Given | When | Then |
| --- | --- | --- | --- |
| C50 | CT-1; CT-8 (E blocked) | `contract.run-billing` billing date 1 Nov (all contracts) | Accepted. SI-1 for CT-1 exactly as C6. No invoice and no number for CT-8. Instead a `contract.record-billing-refusal` step records `contract.billing-refused` {CT-8, 1 Nov, 30 Nov, billing date 1 Nov, errors [`customer.blocked`, `customerId`, `customer-not-blocked`, `customer.update`]} on CT-8's billing stream, with the warning `contract.period-not-billed` (`contract` CT-8, `periodStart` 2026-11-01, `error` `customer.blocked`). `contract.billing-run-completed` {1 Nov, null, 2, 0}. Audited steps: the run, CT-1's `sales.post-invoice`, `contract.record-billing-refusal`; nothing of CT-8's dropped step |
| C51 | As C50 | Simulate C50 | The same steps, events, lines, warning and number preview (SI-1; CT-8 draws none); nothing written, no queue item |
| C52 | CT-1; CT-8 (E blocked); CT-9 "Backup" for D, monthly in advance from 1 Nov, 1 × 20.00 (SERVICES, STANDARD) | Run 1 Nov; then E unblocked; run 2 Nov | 1 Nov: SI-1 for CT-1, CT-8 refused, SI-2 for CT-9: the series has no gap. 2 Nov: SI-3 for CT-8's November, posted 2 Nov, no supply date, VAT date 2 Nov (EE pack); CT-8's refusal is closed (C59) |
| C53 | CT-10 "Licences" for E (blocked), monthly in advance from 1 Sep, 10 × 1.11; CT-1 | Run 1 Nov | Selected: CT-10 September, October, November and CT-1 November. September is refused, so CT-10's October and November are not billed either. One `contract.billing-refused` {CT-10, 1 Sep, 30 Sep, billing date 1 Nov, [`customer.blocked` …]}; SI-1 for CT-1; {1 Nov, null, 4, 0} |
| C54 | CT-1; CT-5 as in C16 but with the USD rate 0.9 valid only from 2 Nov | Run 1 Nov; run 2 Nov | 1 Nov: SI-1 for CT-1; CT-5 refused with `currency.no-rate` (rule `rate-valid-on-date`, the field `sales.post-invoice` gives) suggesting `currency.set-exchange-rate`. 2 Nov: SI-2 for CT-5's November in USD at rate 0.9, posted 2 Nov; the refusal is closed; nobody acted |

### 9.3 Fair use of the run

| # | Given | When | Then |
| --- | --- | --- | --- |
| C55 | Five contracts CT-B1…CT-B5 for C, each 1 × 10.00 monthly in advance from 1 Jan 2026, never billed (January–November due: 55 periods); CT-1 | Run 1 Nov; run 2 Nov | 1 Nov selects 50 in rounds. Round 1 is CT-B1…CT-B5 January and CT-1 November. Rounds 2–9 are February–September of CT-B1…CT-B5. Round 10 has four slots left: CT-B1…CT-B4 October. Billed in due-date order: SI-1…SI-45 January–September (by contract within a month), SI-46…SI-49 CT-B1…CT-B4 October, SI-50 CT-1 November; {1 Nov, null, 50, 6}. Under the old rule CT-1 would have waited, because the 50 oldest are CT-B1…CT-B5 January–October. 2 Nov: SI-51 CT-B5 October, SI-52…SI-56 CT-B1…CT-B5 November; {2 Nov, null, 6, 0} |
| C56 | CT-00 for E (blocked) and the 51 contracts CT-01…CT-51 of C14, all from 1 Nov | Run 1 Nov; run 2 Nov | 1 Nov: CT-00 has no open refusal yet, so it is selected first (code order) and refused; SI-1…SI-49 for CT-01…CT-49; {1 Nov, null, 50, 2}. 2 Nov: CT-00 now has an open refusal and is selected last; all three fit, so SI-50 and SI-51 go to CT-50 and CT-51 and CT-00 is refused again (posted in code order, CT-00's step first); {2 Nov, null, 3, 0} |
| C57 | 52 contracts CT-E01…CT-E52 for E (blocked), from 1 Nov | Runs 1, 2 and 3 Nov | 1 Nov: CT-E01…CT-E50 are tried and refused; `remaining` 2. 2 Nov: CT-E51 and CT-E52 first (no open refusal), then CT-E01…CT-E48 (latest refusal 1 Nov, code order). 3 Nov: CT-E49 and CT-E50 first (latest refusal 1 Nov), then CT-E01…CT-E48. No invoice and no number in any run; 52 queue items, one per contract |

### 9.4 The signal, retries and the schedule

| # | Given | When | Then |
| --- | --- | --- | --- |
| C58 | C50 done | `GET /queue` (and MCP `get_queue`) as `test-user`; read `contract` CT-8 | One item, `contract-billing:CT-8`: title *Contract CT-8 not billed: The customer is blocked.*, command `customer.update`, actor `system` "Contract billing", created at C50's commit time, status `waiting`. No item for CT-1. The record shows the open refusal: 1–30 Nov, refused on 1 Nov (first and latest), the error with code, field, rule and next step (en and et from the catalogue) |
| C59 | C50 done | E unblocked; `contract.bill-period` CT-8 from 1 Nov, billing date 1 Nov (or the next run, as in C52) | SI-2 for CT-8. CT-8's ledger has no open refusal and the queue item is gone, with no other command |
| C60 | CT-8 (E blocked) and the daily `contract-billing` schedule | Occurrences 1, 2 and 3 Nov | Each is Succeeded and records one `contract.billing-refused` for CT-8: period 1 Nov, billing dates 1, 2 and 3 Nov. Still one queue item, created at the first refusal, with 3 Nov as the latest date. CT-8 never draws a number |
| C61 | C50 done | `contract.update` CT-8 description only; then bill-from 1 Dec | The description change keeps the refusal open. The bill-from change saves version 3 and records `contract.billing-refusal-cleared` {CT-8, 1 Nov}; the queue item is gone. While E stays blocked, the 1 Dec run refuses December: a new open refusal and a new item |
| C62 | As C50, with the daily schedule | Two workers run the 1 Nov occurrence; the scheduler retries it after it committed; a person retries C50 with the same command id | One plan: one SI-1 and one `contract.billing-refused`. The retries return the stored result (duplicate) and write nothing; one queue item |
| C63 | As C50, PostgreSQL | E is unblocked, and commits after the run has decided but before the run commits | The run's plan conflicts on what CT-8's dropped step read (customer E) and reruns: SI-1 for CT-1, SI-2 for CT-8, no refusal recorded |
| C64 | As C50 | `contract.run-billing` 1 Nov for CT-8 only; `contract.bill-period` CT-8 from 1 Nov | Both refused with `customer.blocked` (`customerId`), as today: nothing written, no refusal recorded, no queue item |
| C65 | CT-1; CT-8 (E blocked); November closed | Run 1 Nov (all contracts); November soft-closed allowing `sales.post-invoice`, run 1 Nov; E unblocked and November billed for CT-1 and CT-8, then November closed, run 2 Nov | `period.closed` on `billingDate` from the run's own check, before any invoice: no refusal recorded for any contract, no number (as C15). Soft-closed: billed as C50. Nothing due: accepted with no event (C8) |
| C66 | The schedule of §5; CT-1; CT-8 (E blocked) | The clock reaches 1 Nov 04:00:30Z | The occurrence is Succeeded, not Refused. SI-1 for CT-1. CT-8's `contract.record-billing-refusal` is audited in the occurrence's plan with actor `test-user`, and its error suggests `customer.update` (the principal is a person) |
| C67 | 50 contracts CT-E01…CT-E50 for E (blocked), due 1 Nov, and the daily schedule | The 1 Nov occurrence | Succeeded with 52 audited steps: the run, 50 × `contract.record-billing-refusal`, `schedule.record-run`. The dropped invoice steps take no part of the budget. C46 still takes 52 steps when every invoice bills |

### 9.5 Kernel: isolated follow-ups (Kernel.Tests, with a test module; in memory and on PostgreSQL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| C68 | A sync reactor returns an isolated follow-up that is accepted | Execute; simulate | Exactly as a plain follow-up: the same steps, events, audit and result; the fallback never runs |
| C69 | The isolated follow-up draws a number from a series and is then refused by a contributor; a later step of the plan draws from the same series | Execute | The follow-up's events, journal lines, records and number are dropped. The fallback runs in its place, with the errors (code, field, rule, suggested command; no message, no args) in its kernel-filled member. The later step draws the number the dropped step had. The plan commits, and the audit has no record of the dropped step |
| C70 | The isolated follow-up's own sync follow-up is refused | Execute | The whole subtree (the follow-up and its follow-ups) is dropped and the fallback runs once, with the inner step's errors |
| C71 | An isolated follow-up nested inside another isolated follow-up's subtree is refused | Execute | Only the inner subtree is dropped and its fallback runs; the outer follow-up commits |
| C72 | In turn: the fallback is refused; the subtree exceeds the step budget; a step of the subtree needs a person or step-up; a policy rule makes the follow-up suggest-only | Execute | The plan is refused as today, with no isolation; nothing is written |
| C73 | A plan waits for approval; its stored follow-ups include an isolated follow-up that was accepted (or its fallback) | The setup changes so the outcome flips; `approval.approve` | Refused as *follow-ups changed* (reactor-follow-up-policy decision 8): the follow-up and its fallback are different follow-ups |
| C74 | A partner (WASM) sync reactor returns an isolated follow-up with a fallback | As C68–C70 | The same behaviour (design rule 6) |

### 9.6 Changes to approved text

Each needs `villem-approved` with this section:

- **Model, "Billing"**: an amendment note on the refusal and selection rules (decisions 1–7). The posting order and
  the 50-period cap are unchanged.
- **Open questions 3 and 4**: amendment notes. The known limit of open question 3 is superseded for a run over all
  contracts.
- **C37**: the module also handles the internal `contract.record-billing-refusal` and records two new events.
- **C15 and C31**: the outcome as written is unchanged (`period.closed`, nothing billed, no number). The refusal now
  comes from the run step's own check (decision 6), not from a `sales.post-invoice` step. An approved test that
  asserts which step refused, or the field, changes with it.
- **No other scenario changes.** C6–C14, C28–C36 and C41–C49 give the same results under decisions 1–8. C10, C11 and
  C14 are unchanged because the selected periods post in today's order, and C46 and C47 because dropped steps take no
  part of the budget.
- **Changes to other specs (made with the kernel increment):**
  - `docs/specs/reactor-follow-up-policy.md` decision 9 ("a refusal on a follow-up refuses the root") gains one
    exception: the step's own typed refusals of an isolated follow-up (decision 2). Its policy refusals still refuse
    the root.
  - The kernel API, decided in ADR 0044. Proposal:
    - a sync reactor returns, among its commands, a kernel record `IsolatedFollowUp(Command FollowUp, Command
      Fallback)`;
    - the fallback's type has one `[ServerFilled]` member of type `IReadOnlyList<RefusalError>` that the kernel fills,
      where `RefusalError` is (code, field, rule, suggested command name);
    - partner reactors get the same option in their reaction output.

  Implementation pages to update: `docs/system/components/Kernel.md` and `Contracts.md`.

**Labels (en / et).**

- `contract.record-billing-refusal`: "Record contract billing refusal" / "Salvesta lepingu arveldamise keeldumine".
- `contract.billing-refused`: "Contract billing refused" / "Lepingu arveldamisest keelduti".
- `contract.billing-refusal-cleared`: "Contract billing problem cleared" / "Lepingu arveldamise probleem kõrvaldatud".
- Warning `contract.period-not-billed`:
  - text: "Contract {contract} was not billed for the period from {periodStart}." / "Lepingut {contract} ei
    arveldatud perioodi eest alates {periodStart}.";
  - next step: "Fix what the error names; the next billing run bills the period." / "Paranda vea põhjus; järgmine
    arveldus arveldab perioodi.".

**Invariants added (property-tested).**

- Invoice numbers stay gapless whichever contracts of a run are refused, in any mix and order.
- When everything due fits in one run, a run that refuses some contracts commits for the other contracts exactly the
  events, lines and numbers that the same run commits when the refused contracts are not due.
- A run never bills a later period of a contract after refusing an earlier one in the same run.
- A contract has exactly one queue item while it has an open refusal, and none otherwise. A refusal is open from
  `contract.billing-refused` until its period is invoiced or `contract.billing-refusal-cleared`.
- Simulate equals execute, refusals and warnings included. "Never billed twice" and "one mark per invoice" hold as
  before.

### 9.7 Open questions (with the author's recommendation)

1. **Who decides the kernel change.** Isolated follow-ups amend an approved spec (reactor-follow-up-policy decision 9),
   but not the design doc: a plan still commits atomically in one transaction (architecture.md, kernel). Recommendation:
   Villem's `villem-approved` on this section covers it, and the orchestrator logs it on #194. No design-doc change.
2. **Setup errors that hit every contract** (for example the invoice series removed) give one queue item per contract,
   not one for the company. Recommendation: accept that now, and group items by error code later if it happens in
   practice.
3. **A queue item for a refused occurrence of any schedule** (the issue's "visible alert for a refused occurrence").
   After this section, a billing occurrence is refused only for company-wide reasons: a closed period or access. That
   gap exists for every schedule, not just contracts. Recommendation: a separate issue for a scheduler queue source:
   an item while a schedule's last outcome is Refused, gone after the next Succeeded or Skipped occurrence.
4. **Personal data in stored errors.** `contract.billing-refused` keeps code, field, rule and suggested command only,
   and drops the message and args (decision 4). `schedule.run-recorded` still stores full messages. Recommendation:
   the spec reviewer confirms this, and a separate issue applies the same rule to the scheduler's run records.
