# Slice 3 — services: calendars, resources, projects, time and expenses, project billing and WIP

**Goal.** A service company runs its month in New Day: it keeps a working calendar (public holidays from the
country pack), sets up its people as resources with cost and sales prices, creates projects for customers with
tasks, a budget and a billing method, records time and expenses against tasks (agents may record, a person
approves), bills projects through the existing sales invoice (time and materials, fixed price, milestones),
credits a project invoice to bill again, and posts project work in progress at month end.

**Status.** Draft by the services test author, 30 Nov 2026 (Slice 3 brief). Agents build from it; Villem reviews
afterwards (changes after review become follow-up issues).

**Issues.** #61 (company calendars and working days: only what resources and capacity need; due dates in working
days stay open), #73 (resources and capacity), #74 (projects and project structure), #75 (time and expenses),
#76 (project billing: time and materials, fixed price, milestones). Each issue builds only what this spec needs.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, journal
lines (debit positive) or a typed error (`code`, field). Amounts in EUR (the base currency). Every scenario is also
simulated: the simulation returns the same events, lines and number preview and writes nothing (design rule 3).

## Model

- **Modules.** Calendars are finance setup (`NewDay.Modules.Finance`, contract prefix `calendar.*`), because due
  dates, delivery promises and MRP will use them too. Resources, projects, entries, billing and WIP are a new core
  module `NewDay.Modules.Projects` (module `projects`), country-neutral, referencing finance and sales through their
  public types; sales and finance do not know it.
- **Holidays.** A calendar names a *holiday set* (data, e.g. `EE`). The chained provider slot
  `finance.public-holidays` answers a set and a year with that year's public holidays, or null for a set it does not
  know. `Localization.EE` answers set `EE` (`EstonianHolidays`). The core never names a set.
- **Calendar** (versioned record `finance.calendar/{company}:{code}`): working weekdays, hours per working day, an
  optional holiday set, and the company's own non-working days. Working hours over a range =
  hours per day × days that are a working weekday, not a public holiday of the set and not a non-working day
  (`WorkingCalendars.WorkingHours`).
- **Resource** (versioned record `projects.resource/{company}:{id}`): a person who records time, with a calendar,
  an optional sign-in user (the link to the employee until employee records exist) and a dated price list:
  the creation row (no date) and rows from `resource.set-price` (unit cost and unit price, base currency, up to 6
  decimals). The price for a day is the row with the latest valid-from on or before it, else the creation row. Its
  record shows its capacity this month and next, computed on read from its calendar (§12).
- **Project** (versioned record `projects.project/{company}:{code}`): a code (1–20 of `A–Z 0–9 . - _`), name,
  customer, billing method (`TimeAndMaterials`, `FixedPrice`, `Milestones`), the product posting group and tax
  category of its invoice lines, tasks (code, name, billable), budget lines (task, optional resource, description,
  quantity, unit cost, unit price), a billing plan (code, description, amount, date) for fixed price and milestones,
  resource prices that override the resources' unit prices on this project, dimensions copied onto its invoice and
  WIP lines, and optional start and end dates. Budget cost and budget value are Σ round(quantity × unit cost/price, 2).
- **Entries** (event-sourced streams `projects.entry/{company}:{entry id}`): a time entry (resource, hours) or an
  expense (amount) on a task, `Submitted` when recorded, then `Approved` (by a person), `Rejected` or, after
  approval, `Reversed`. Unit cost and unit price are fixed when the entry is recorded: cost from the resource's price
  for the entry date; price from the project's resource price, else the resource's. Cost and value are rounded per
  entry, half away from zero, at currency precision. An expense's cost is its amount and its value the billable
  amount (default the amount). On a fixed-price or milestone project entries are never billable (cost tracking
  only). Entries post nothing to the G/L: they are the project ledger. Receipts are attachments of the entry's
  stream (`attachment.add`), as for any record.
- **Project ledger** (event-sourced stream `projects.ledger/{company}:{code}`, state `ProjectLedgerState`): milestone
  completions, the project's invoices and credit memos, and the WIP posted so far.
- **Project position** (synchronous projection `projects.position/{company}:{code}`, state `ProjectPosition`): hours
  awaiting approval, approved hours, actual cost (approved time and expenses), unbilled hours and value (approved,
  billable, not invoiced), invoiced net (less credit memos) and WIP posted. The projects workbench shows it beside
  the budget; billing validates against the entries themselves.
- **Billing.** `project.invoice-time-and-expenses` and `project.invoice-billing-plan` decide which entries or plan
  lines to bill and run `sales.post-invoice` for the project's customer **as a follow-up step of the same plan**, so
  the invoice is numbered, taxed and posted by the existing sales posting engine, and the entries or plan lines are
  marked invoiced in the same transaction (`project-entry.invoiced`, `project.invoiced`). If the invoice is refused
  (closed period, setup), nothing is marked. One invoice line per entry: time composed by `projects.invoice-line-text` (invoice-line-person-names, #508), by default `"{date} {role}: {description}"`, or `"{date} {description}"` without a role,
  with quantity = hours and unit price = the entry's unit price; expense `"{date} {description}"`, 1 × value
  (dates `yyyy-MM-dd`); ordered by date, time before expense, then entry id. Plan lines: one line each, its
  description, 1 × amount. The invoice's supply date (its tax point under the category's rules) is the billing
  period end (`upTo`) for time and materials, the plan line's date for fixed price, the completion date for
  milestones.
- **Crediting.** `sales.post-credit-memo` of a project invoice (the existing compensating command) makes its entries
  or plan lines uninvoiced again in the same transaction (`project-entry.invoice-credited`,
  `project.invoice-credited`), so they can be billed again.
- **WIP** (open question 3). Work in progress is the **sales value of earned, unbilled work**: approved billable
  entries dated on or before the as-of date (time and materials), fixed-price plan lines dated on or before it, and
  milestones completed on or before it, each unless invoiced by an invoice posted on or before the as-of date.
  `project.post-wip` posts the change since the last WIP posting of the project: WIP account (party
  `project:{code}`) against the WIP revenue account of the company's project posting setup. If the setup names other accounts than
  the last posting used, the posting also reverses the posted WIP there and posts it on the new accounts. So the WIP
  accounts' balance for `project:{code}` always equals the WIP of the project's last WIP posting.

Test data: company EE (Demo OÜ, base EUR, fiscal year 2026, Estonian pack applied), customer **C** "Acme OÜ"
(DOMESTIC, 14 days). Calendar **STANDARD**: Monday–Friday, 8 h, holiday set `EE`. Resources **R1** "Mari Maasikas"
(unit cost 30.00, unit price 80.00) and **R2** "Jaan Tamm" (25.50, 65.00), both STANDARD. Project **WEB-1** "Acme web
shop": customer C, time and materials, SERVICES, STANDARD; tasks ANALYSIS "Analysis", DEV "Development" (billable)
and PM "Project management" (not billable); budget ANALYSIS R1 20 h × 30.00/80.00, DEV R2 80 h × 25.50/65.00.
Accounts the tests create for WIP: 1250 "Viitlaekumised projektidelt" (asset) and 3050 "Projektide arveldamata tulu
muutus" (income).

The month of WEB-1 ("the month"):

| Entry | What | Cost | Value |
| --- | --- | --- | --- |
| E1 | R1, ANALYSIS, Mon 2 Nov, 6.5 h "Requirements workshop" | 195.00 | 520.00 |
| X1 | Expense, ANALYSIS, 2 Nov, "Taxi to client" 18.40 (resource R1) | 18.40 | 18.40 |
| E2 | R2, DEV, 3 Nov, 8 h "Checkout page" | 204.00 | 520.00 |
| E3 | R2, DEV, 4 Nov, 7.25 h "Checkout page" | 184.88 | 471.25 |
| E4 | R1, PM, 5 Nov, 2 h "Weekly status" (not billable) | 60.00 | 160.00 |

## 1. Calendars (#61)

| # | Given | When | Then |
| --- | --- | --- | --- |
| J1 | Company EE | `calendar.create` STANDARD "Standard week", Mon–Fri, 8 h, holiday set `EE` | Calendar record version 1 with exactly those values, no non-working days; no events |
| J2 | — | `calendar.create` with a malformed code; an existing code; a blank name; no working days or a weekday twice; hours 0, 24.5 or 7.555; holiday set `XX` that no provider knows | `calendar.code-invalid` (`code`); `calendar.exists` (`code`) suggesting `calendar.update`; `calendar.name-required` (`name`); `calendar.working-days-invalid` (`workingDays`); `calendar.hours-invalid` (`hoursPerDay`); `calendar.holiday-set-unknown` (`holidaySet`); errors of one command together |
| J3 | `Localization.EE` | Holidays of set `EE` for 2026 | 1 Jan, 24 Feb, 3 Apr (Good Friday), 5 Apr (Easter Sunday), 1 May, 24 May (Pentecost), 23 Jun, 24 Jun, 20 Aug, 24 Dec, 25 Dec, 26 Dec, in date order; for 2027 the movable ones are 26 Mar, 28 Mar and 16 May |
| J4 | STANDARD | Working hours | November 2026: 21 days, 168 h; December 2026: 21 days, 168 h (24 and 25 Dec are holidays); the same December without a holiday set: 184 h; with 31 Dec as a company non-working day: 160 h. Saturday 7 Nov and Thursday 24 Dec 2026 are not working days, Monday 2 Nov is |
| J5 | STANDARD version 1 | `calendar.update` non-working days [31 Dec 2026] | Version 2 with it; the holiday set given as explicit null → version 3 without a set, left out → kept; an update that changes nothing saves nothing; stale `expectedVersion` → `calendar.version-conflict` (`expectedVersion`); unknown code → `calendar.not-found` (`code`) suggesting `calendar.create` |

## 2. Resources and capacity (#73)

| # | Given | When | Then |
| --- | --- | --- | --- |
| J6 | STANDARD | `resource.create` R1 "Mari Maasikas", unit cost 30.00, unit price 80.00, calendar STANDARD, user `mari@dev` | Resource record version 1: not blocked, one price row (no valid-from, 30.00, 80.00) |
| J7 | — | `resource.create` with an empty id; R1's id again; a blank name; a negative unit cost or one with 7 decimals; a negative unit price; an unknown calendar | `resource.id-required` (`resourceId`); `resource.exists` (`resourceId`) suggesting `resource.update`; `resource.name-required` (`name`); `resource.unit-cost-invalid` (`unitCost`); `resource.unit-price-invalid` (`unitPrice`); `calendar.not-found` (`calendarCode`) suggesting `calendar.create` |
| J8 | R1 | `resource.set-price` from 16 Nov 2026: 32.00 / 85.00; then again from 16 Nov: 33.00 / 86.00 | Version 2 with rows [creation, 16 Nov 32.00/85.00]; version 3 replaces the 16 Nov row (still two rows); unknown resource → `resource.not-found` (`resourceId`) suggesting `resource.create` |
| J9 | R1 version 1 | `resource.update` name "Mari Kask", blocked true, user given as null | Version 2: renamed, blocked, no user, prices unchanged; stale `expectedVersion` → `resource.version-conflict`; unknown → `resource.not-found` |
| J10 | R1 on STANDARD | Capacity | The resource's capacity over a range is its calendar's working hours (J4): 168 h in November 2026 |

## 3. Projects and project structure (#74)

| # | Given | When | Then |
| --- | --- | --- | --- |
| J11 | C, R1, R2 | `project.create` WEB-1 | Project record version 1 with the tasks, budget lines, no billing plan; budget cost 2640.00 (600.00 + 2040.00) and budget value 6800.00 (1600.00 + 5200.00) |
| J12 | — | `project.create` with: malformed code; blank name; unknown customer; unknown product group; unknown tax category; no tasks; a task code twice, a malformed task code, a blank task name; a budget line on an unknown task, with an unknown resource, quantity 0, a negative unit price; a resource price twice for one resource; end date before start date; an unknown dimension value — header errors together, task errors together, budget errors together | `project.code-invalid` (`projectCode`); `project.name-required` (`name`); `customer.not-found` (`customerId`); `posting.group-not-found` (`productGroup`); `tax.category-not-found` (`taxCategory`); `project.tasks-required` (`tasks`); `project.task-duplicate` (`tasks[1].code`), `project.task-code-invalid` (`tasks[i].code`), `project.task-name-required` (`tasks[i].name`); `project.budget-task-not-found` (`budget[i].taskCode`), `resource.not-found` (`budget[i].resourceId`), `project.budget-quantity-invalid` (`budget[i].quantity`), `project.budget-price-invalid` (`budget[i].unitPrice`); `project.resource-price-duplicate` (`resourcePrices[1].resourceId`); `project.end-before-start` (`endDate`); `dimension.value-not-found` (on `dimensions…`) |
| J13 | — | Billing plan: a time-and-materials project with a plan; a fixed-price or milestone project without one; a line amount of 0, −1 or 1.005; a line code twice; a blank line description | `project.billing-plan-not-allowed` (`billingPlan`); `project.billing-plan-required` (`billingPlan`); `project.plan-line-amount-invalid` (`billingPlan[i].amount`); `project.plan-line-duplicate` (`billingPlan[1].code`); `project.plan-line-description-required` (`billingPlan[i].description`) |
| J14 | WEB-1 | `project.create` WEB-1 again | `project.exists` (`projectCode`) suggesting `project.update` |
| J15 | WEB-1 version 1 | `project.update` name and tasks + TEST "Testing" | Version 2; left-out members kept; nothing changed → nothing saved; stale `expectedVersion` → `project.version-conflict` (`expectedVersion`); unknown → `project.not-found` (`projectCode`) suggesting `project.create` |
| J16 | WEB-1 with an entry on ANALYSIS (in any status, rejected too) | `project.update` tasks without ANALYSIS | `project.task-in-use` (`tasks`) |
| J17 | Fixed-price project with F1 invoiced | `project.update` billing plan with F1's amount changed (or F1 removed) | `project.plan-line-locked` (`billingPlan`); changing the uninvoiced F2 is accepted. A completed milestone is locked the same way |

## 4. Time and expenses (#75)

| # | Given | When | Then |
| --- | --- | --- | --- |
| J18 | WEB-1 | `project-entry.record-time` E1 | `project-entry.time-recorded` {E1, WEB-1, ANALYSIS, R1, "Mari Maasikas", 2 Nov, 6.5, "Requirements workshop", billable, unit cost 30.00, unit price 80.00, cost 195.00, value 520.00}; entry Submitted; position: submitted 6.5 h, nothing approved |
| J19 | WEB-1 with resource price R2 = 70.00 | Record E2 | Unit price 70.00, value 560.00 (cost 204.00 from the resource) |
| J20 | R1 priced 32.00/85.00 from 16 Nov | 1 h on Fri 13 Nov and 1 h on Mon 16 Nov | 30.00/80.00 and 32.00/85.00 |
| J21 | — | R2, 0.15 h | Cost 3.83 (3.825 half away from zero), value 9.75 |
| J22 | — | 2 h on PM, billable left out; 1 h on ANALYSIS with billable false | Both not billable; on a fixed-price project every entry is not billable and an explicit `billable: true` is refused `project-entry.billable-not-allowed` (`billable`) |
| J23 | — | Time entry with: empty entry id; an existing entry id; hours 0, 24.5 or 0.125; a blank description; unknown project, task or resource; a blocked resource; a date outside the project's dates; 16 h then another 9 h for R1 on one day | `project-entry.id-required` (`entryId`); `project-entry.exists` (`entryId`); `project-entry.hours-invalid` (`hours`); `project-entry.description-required` (`description`); `project.not-found` (`projectCode`), `project.task-not-found` (`taskCode`), `resource.not-found` (`resourceId`); `resource.blocked` (`resourceId`); `project-entry.outside-project-dates` (`date`); `project-entry.day-over-24-hours` (`hours`), counted across projects and without rejected entries — exactly 24 h, another resource or another day is accepted |
| J24 | WEB-1 | `project-entry.record-expense` X1; another with billable amount 25.00 | `project-entry.expense-recorded` {X1, WEB-1, ANALYSIS, R1, 2 Nov, "Taxi to client", billable, cost 18.40, value 18.40}; the second has value 25.00. Amount 0 or 1.005 → `project-entry.amount-invalid` (`amount`); billable amount −1 → `project-entry.billable-amount-invalid` (`billableAmount`) |
| J25 | — | One plan: record X1, then `attachment.add` of the receipt to X1's stream | Both commit; X1's attachments list the receipt |
| J26 | E1 and X1 submitted | A person runs `project-entry.approve` [E1, X1] | `project-entry.approved` for each; position: submitted 0, approved 6.5 h, actual cost 213.40, unbilled 6.5 h and 538.40 |
| J27 | E1 submitted | An agent (or a plugin or the system) approves | `project-entry.approval-needs-person`; nothing saved. An agent may record time: its entries wait for a person |
| J28 | — | Approve: an empty list; an unknown id; an approved entry; one id twice | `project-entry.entries-required` (`entryIds`); `project-entry.not-found` (`entryIds[i]`); `project-entry.not-submitted` (`entryIds[i]`); `project-entry.duplicate` (`entryIds[1]`) |
| J29 | E1 submitted | `project-entry.reject` | `project-entry.rejected`; not in the position; rejecting it again → `project-entry.not-submitted` (`entryId`) |
| J30 | E1 approved | `project-entry.reverse` | `project-entry.reversed`; position back to zero. A submitted entry → `project-entry.not-approved` (`entryId`) suggesting `project-entry.reject`; an invoiced entry → `project-entry.invoiced` (`entryId`) suggesting `sales.post-credit-memo`; an unknown entry → `project-entry.not-found` (`entryId`) |
| J31 | The month, all approved | Position of WEB-1 | Approved 23.75 h, actual cost 662.28, unbilled 21.75 h and 1529.65 (E4 is not billable); #75's done-when |

## 5. Project billing (#76)

| # | Given | When | Then |
| --- | --- | --- | --- |
| J32 | The month, all approved | `project.invoice-time-and-expenses` WEB-1, up to 30 Nov, posting 30 Nov | A `sales.post-invoice` step posts SI-1 to C: lines "2026-11-02 Requirements workshop" 6.5 × 80.00, "2026-11-02 Taxi to client" 1 × 18.40, "2026-11-03 Checkout page" 8 × 65.00, "2026-11-04 Checkout page" 7.25 × 65.00 (R1 and R2 have no role and no settings record exists; invoice-line-person-names, #508) (SERVICES, STANDARD); net 1529.65, VAT 367.12, total 1896.77; VAT date 30 Nov; due 14 Dec. Lines: 1200 debit 1896.77 (party C), 3000 credit 1529.65, 2410 credit 367.12. `project.invoiced` {WEB-1, SI-1, 30 Nov, 1529.65, [E1, X1, E2, E3]}; each `project-entry.invoiced` with SI-1; E4 stays uninvoiced; position: unbilled 0 h and 0.00, invoiced 1529.65 |
| J33 | — | Simulate J32 | Same lines and events with the number preview SI-1; nothing written |
| J34 | The month | Up to 3 Nov | SI-1 bills E1, X1, E2: net 1058.40, VAT 254.02, VAT date 3 Nov; E3 stays unbilled (7.25 h, 471.25) |
| J35 | The month | Entries [E2] only | SI-1 of 520.00 net; E1, X1, E3 stay unbilled |
| J36 | J32 done | Bill WEB-1 up to 30 Nov again (a new command); bill [E1] | `project.nothing-to-bill` (`upTo`); `project-entry.already-invoiced` (`entryIds[0]`) naming SI-1; no number drawn |
| J37 | — | Entries [E…] that are submitted, not billable (E4), of another project, dated after `upTo` | `project-entry.not-approved`, `project-entry.not-billable`, `project-entry.not-in-project`, `project-entry.after-up-to`, each on `entryIds[i]` |
| J38 | — | Bill a fixed-price project for time; an unknown project | `project.billing-method-mismatch` (`projectCode`); `project.not-found` (`projectCode`) |
| J39 | The month; November closed | Bill posting 30 Nov | `period.closed`; no entry marked invoiced, no number drawn |
| J40 | WEB-1 with dimension PROJECT = WEB-1 | Bill | The revenue line carries the project's dimension set |
| J41 | FIX-1: fixed price for C, plan F1 "November instalment" 5000.00 (30 Nov), F2 "December instalment" 5000.00 (31 Dec) | `project.invoice-billing-plan` FIX-1 [F1], posting 30 Nov | SI-1 with one line "November instalment" 1 × 5000.00; 1200 debit 6200.00, 3000 credit 5000.00, 2410 credit 1200.00; VAT date 30 Nov; `project.invoiced` {FIX-1, SI-1, 30 Nov, 5000.00, [], [F1]}; F1 invoiced SI-1 |
| J42 | F1 invoiced | [F1] again; [ZZ]; []; [F2, F2]; a time-and-materials project | `project.plan-line-invoiced` (`lineCodes[0]`); `project.plan-line-not-found` (`lineCodes[0]`); `project.plan-lines-required` (`lineCodes`); `project.plan-line-duplicate` (`lineCodes[1]`); `project.billing-method-mismatch` (`projectCode`) |
| J43 | FIX-1 | [F2] posting 30 Nov | VAT date 31 Dec: the billing period's end is the tax point (design doc, KMS §11(4) in the pack's terms) |
| J44 | MS-1: milestones for C, M1 "Design approved" 4000.00 (planned 15 Nov), M2 "Go-live" 12400.00 (planned 15 Dec) | Invoice [M1] before it is completed | `project.milestone-not-completed` (`lineCodes[0]`) suggesting `project.complete-milestone` |
| J45 | MS-1 | `project.complete-milestone` M1 on 12 Nov | `project.milestone-completed` {MS-1, M1, 12 Nov}; again → `project.milestone-already-completed` (`lineCode`); unknown line → `project.plan-line-not-found` (`lineCode`); on a fixed-price project → `project.billing-method-mismatch` (`projectCode`) |
| J46 | M1 completed 12 Nov | Invoice [M1], posting 20 Nov | SI-1 4000.00 + 960.00 = 4960.00; VAT date 12 Nov: the completion date is the tax point (#76) |
| J47 | MS-1 | One plan: complete M2 on 15 Dec, invoice [M2] posting 15 Dec ("Milestone 2 reached, bill €12,400") | Simulated first: SI-1 previewed, 3000 credit 12400.00, nothing written; executed: the same |
| J48 | M1 completed 12 Nov, M2 completed 15 Dec | Invoice [M1, M2] | `project.plan-line-dates-differ` (`lineCodes`): one invoice has one tax point |
| J49 | J32 done | `sales.post-credit-memo` SI-1 on 2 Dec | SC-1; `project.invoice-credited` {WEB-1, SI-1, SC-1, …}; E1, X1, E2, E3 uninvoiced; position unbilled 21.75 h and 1529.65, invoiced 0.00; billing again gives SI-2 with the same lines |
| J50 | J46 done | Credit SI-1 | M1 uninvoiced but still completed (12 Nov); invoicing [M1] again gives SI-2 |
| J51 | J32 done | Retry J32 with the same command id (same plan or a new one) | The stored result: SI-1 again, nothing new written |
| J52 | The month, PostgreSQL | Two different commands bill WEB-1 up to 30 Nov at the same moment | Exactly one invoice (SI-1); the other is rerun on the new state and refused `project.nothing-to-bill`; every entry invoiced once |

## 6. Project work in progress

| # | Given | When | Then |
| --- | --- | --- | --- |
| J53 | Accounts 1250, 3050 | `project.set-posting-setup` WIP 1250, WIP revenue 3050 | Setup record version 1. Unknown account → `account.not-found`, blocked → `account.blocked`, no direct posting (1200) → `account.no-direct-posting`, on `wipAccount` / `wipRevenueAccount`; the same account twice → `project.wip-accounts-same` (`wipRevenueAccount`) |
| J54 | The month, all approved, nothing invoiced | `project.post-wip` WEB-1 as of 30 Nov | Entry on 30 Nov, document WEB-1: 1250 debit 1529.65 (party `project:WEB-1`), 3050 credit 1529.65; `project.wip-posted` {WEB-1, 30 Nov, 30 Nov, wip 1529.65, previous 0, change 1529.65}; position and ledger WIP 1529.65 |
| J55 | J54 | `project.post-wip` as of 30 Nov again | Accepted; no event and no journal entry (only the command's own audit record, as for every committed command), so the last WIP as-of date stays that of the last posting |
| J55a | J54; the posting setup then moved to WIP 1260, WIP revenue 3060 | `project.post-wip` as of 30 Nov again | The accounts changed, so it posts even though the amount did not: 1250 credit 1529.65, 3050 debit 1529.65, 1260 debit 1529.65 (party `project:WEB-1`), 3060 credit 1529.65; `project.wip-posted` {WEB-1, 30 Nov, 30 Nov, wip 1529.65, previous 1529.65, change 0}. J55 (nothing posted) applies only when neither the amount nor the accounts changed (orchestrator decision, 1 Dec) |
| J56 | J54; SI-1 posted 2 Dec up to 30 Nov | WIP as of 30 Nov; then as of 31 Dec | As of 30 Nov still 1529.65 (invoiced after it): no event and no journal entry; as of 31 Dec: 1250 credit 1529.65, 3050 debit 1529.65, WIP 0 |
| J57 | The month: E1, X1, E2, E3 approved; E4 approved (not billable); a submitted entry on 3 Nov; a reversed entry on 2 Nov | WIP as of 3 Nov | 1058.40 (E1, X1, E2 only) |
| J58 | MS-1: M1 completed 12 Nov, not invoiced; FIX-1 not invoiced | WIP as of 30 Nov | MS-1: 4000.00; FIX-1: 5000.00 (F1 dated 30 Nov; F2 dated 31 Dec is not earned yet) |
| J59 | — | No posting setup; as of 31 Oct after a posting as of 30 Nov; November closed; unknown project | `setup.missing-account` suggesting `project.set-posting-setup`; `project.wip-as-of-before-last` (`asOf`); `period.closed`; `project.not-found` (`projectCode`) |
| J60 | J54 | The party balance of `project:WEB-1` on 1250 | 1529.65, read from the ledger (`IKernelHistory`); explain lists the WIP entry with its command `project.post-wip` |

## 7. Contracts, scopes and MCP

| # | Given | When | Then |
| --- | --- | --- | --- |
| J61 | The command records | Build | `calendar.*`, `resource.*`, `project.*` and `project-entry.*` are in the generated JSON Schemas, REST, MCP tools (`project_create`, `project_entry_record_time`, `project_invoice_time_and_expenses`, …) and UI metadata with en and et labels on every command and field; CI fails if `contracts/` drifts |
| J62 | — | Authorize | `calendar.*` and `project.set-posting-setup` need `setup.admin`; `resource.*` needs `resource.write`; other `project.*` need `project.write`, except `project.invoice-time-and-expenses`, `project.invoice-billing-plan` and `project.post-wip`, which need `project.post`; `project-entry.record-time`, `.record-expense`, `.reject` and `.reverse` need `time.write`; `project-entry.approve` needs `time.approve`. The dev Accountant (Bookkeeping) gets the resource, project and project-entry commands, listed one by one (a `project.*` wildcard would overlap `project.set-posting-setup` and give the token `setup.admin`); `calendar.*` and `project.set-posting-setup` stay admin-only (orchestrator decision, 1 Dec) |
| J63 | Claude over MCP with `time.write` | "Record 6.5 h for Mari on WEB-1 analysis on 2 Nov" | The entry is recorded and waits for approval; `project_entry_approve` is refused for the agent (J27) |

## 8. UI (views as data)

| # | Given | When | Then |
| --- | --- | --- | --- |
| J64 | Signed in | Navigation | Lists "Projects" ("Projektid"), "Resources" ("Ressursid"), "Time and expenses" ("Aeg ja kulud"), "Calendars" ("Kalendrid") |
| J65 | A project | Open it | Fields, tasks, budget vs actual cost vs WIP (from the position), unbilled hours and value, billing plan with completion and invoice per line; actions: record time, record expense, invoice time and expenses, invoice billing plan, complete milestone, post WIP; related entries and invoices; History |
| J66 | A resource | Open it | Prices, calendar, capacity this month and next month in hours, History |
| J67 | Entries waiting for approval | "Time and expenses" filtered to submitted | Approve and Reject per entry (Approve shown to people only) |

## 9. Demo data

| # | Given | When | Then |
| --- | --- | --- | --- |
| J68 | Demo company with its demo data | `EstonianDemoCompany.DemoProjectsPlan` | Calendar STANDARD (EE holidays), resources Mari Maasikas and Jaan Tamm, WIP accounts 1250 and 3050 with the project posting setup, a time-and-materials project for the first demo customer; fixed ids per company; running it again is a duplicate that writes nothing |

## 10. Entry indexes that stay small (#286)

Billing, WIP and the task-in-use check used to read one row per project holding every entry it ever had
(`projects.entries`), rewritten on every entry event, so a billing or WIP posting was rerun whenever anyone recorded
time on the project. These scenarios pin the split (open question 16); J1–J68 keep their outcomes unchanged.

| # | Given | When | Then |
| --- | --- | --- | --- |
| J69 | The month recorded | Approve, bill, credit, reverse | The project's *unbilled* row (`projects.unbilled/{company}:{code}`, state `ProjectUnbilledEntries`) holds exactly the approved, billable, uninvoiced entries: none while the month is only submitted; E1, X1, E2, E3 after approval (not E4, not billable; never a rejected one), each with its kind, task, date, quantity, cost and value as recorded, status Approved and no invoice; E3 only after billing up to 3 Nov; none after billing the rest; E1, X1, E2 again after crediting SI-1; a reversed entry leaves it |
| J70 | WEB-1 | Twelve weeks, each: record five entries, approve them, bill up to the week's Friday (one entry each week dated the Saturday after) | After every billing the unbilled row holds only the entries dated after that billing's `upTo` (at most one week's), so its size does not grow with the project's history |
| J71 | The month recorded and approved | — | No row keeps every entry of the project: the per-project full index `projects.entries` is no longer written. J16 (task in use, rejected entries too) still holds |
| J72 | The month approved, PostgreSQL | Two people (R1 and R2) record time on WEB-1 DEV for the same day, one committing while the other's command is between deciding and committing; and twenty such recordings in parallel | Both commit on their first attempt (no rerun, no `KernelConflictException`); the position's submitted hours are the sum of both |
| J73 | The month approved, PostgreSQL | While `project.invoice-time-and-expenses` up to 30 Nov, `project.post-wip` as of 30 Nov or `project-entry.approve` [E3] is between deciding and committing, R1 records a new entry on WEB-1; and while a recording is in flight, the billing commits | Each commits on its first attempt with what it decided: SI-1 bills E1, X1, E2, E3 (1529.65), WIP 1529.65; the new entry stays submitted and unbilled |
| J74 | Any history | Rebuild the unbilled rows from the event log (replay, and the first start of a database whose log predates them, #271) | Identical to the rows folded commit by commit (state and version); on PostgreSQL identical to the in-memory kernel's |

## 11. Edit shows the project as it is (#352)

Found by Villem on 2 Dec: *Edit* on WEB-1 opened "Change project" with empty Tasks, Budget, Billing plan, Resource
prices and Dimensions grids and empty dates, and the simulation said `project.tasks-required`. A form sends every grid
(an empty grid is an empty list, which replaces), so *Edit* must show the project as it is: then *Add line* adds to
what exists and submitting the form unchanged changes nothing (open question 17).

Given for J75–J80: dimension PROJECT "Project" with value WEB "Web shop"; **WEB-1** as in the test data, plus start
date 1 Nov 2026, end date 31 Dec 2026, resource price R1 85.00, dimension PROJECT = WEB and a third budget line PM,
no resource, "Status meetings" 10 × 30.00 / 0.00 (budget cost 2940.00, value 6800.00).

| # | Given | When | Then |
| --- | --- | --- | --- |
| J75 | WEB-1 | Open its record (`GET /records/project/WEB-1`) | Besides J65's fields the record carries every list `project.update` takes, line fields named as the command names them: `tasks` (code, name, billable); `budget` (taskCode; `resourceId` as a reference `{ id, label: the resource's name }`, `{ R1, "Mari Maasikas" }`, null on the PM line; description, quantity, unitCost, unitPrice); `billingPlan` (code, description, amount, date, and for display completedOn and invoiceNo); `resourcePrices` (`resourceId` as `{ id, label }`, unitPrice 85.00); `dimensions` (dimension PROJECT, value WEB: the codes the command takes); `startDate` 2026-11-01 and `endDate` 2026-12-31. The generated UI metadata of the record lists them, the two resource fields as references to `resource`, with en and et labels |
| J76 | That record | Its *Edit* action (`project.update`) | Prefills `projectCode` (`$self`), `name`, `tasks`, `budget`, `billingPlan`, `resourcePrices`, `dimensions`, `startDate` and `endDate` from the record's fields of the same names, and `expectedVersion` (`$version`). For each list, every line field of the command is a line field of the record with the same name, so the copied lines have exactly the command's shape |
| J77 | Signed in, WEB-1 open | *Edit* | "Change project" shows every task, budget line (resource by name, none on the PM line), resource price (resource by name) and dimension, and both dates, as on the record. The simulation on opening runs without a field being touched and gets the record's lists and dates (references as their ids; only the command's line fields, so no `completedOn` or `invoiceNo`; `resourceId: null` on the PM line) and `expectedVersion` = the record's version. On FIX-1 with F1 invoiced the billing plan is F1 and F2 as stored. *Add line* under Budget adds a fourth line after the three |
| J78 | WEB-1; FIX-1 with F1 invoiced; MS-1 with M1 completed; WEB-1 with E1 recorded on ANALYSIS | `project.update` with every list and both dates exactly as stored (the *Edit* form submitted unchanged), `expectedVersion` the current version; also with amounts equal in value but written at another scale (30 for 30.00) | Accepted, simulated and executed alike; nothing saved: no events, no new record version, the state unchanged (J15 "nothing changed → nothing saved"). The unchanged invoiced F1 or completed M1 is not `project.plan-line-locked`, the unchanged ANALYSIS is not `project.task-in-use` |
| J79 | WEB-1 version 1 | *Edit*, *Add line* under Budget: DEV, R1, "Code review", 5 × 30.00 / 80.00, submit | Version 2: the three budget lines unchanged and in order, the new line last; budget cost 3090.00 and value 7200.00; tasks, resource prices, dimensions and dates unchanged |
| J80 | Signed in | Open "Change project" (from *Edit*) | Laid out like "New project": a first section with project, name, start date and end date, then the grids under the headings "Tasks", "Budget", "Billing plan" and "Prices and dimensions" ("Ülesanded", "Eelarve", "Arveldusplaan", "Hinnad ja dimensioonid"), the create form's section titles. Expected version is not shown but is sent. A form view for `project.update` shipped by the projects module (views as data, open question 19) |

## 12. Capacity on the resource record (#297)

J66 asks the resource record for its capacity this month and next month in hours. Open question 15 deferred it
because a record read could not ask the holiday slot. Record reads can now ask slots over committed state
(`ReadScope.Committed`), so the record computes its capacity on every read (open question 21). J1–J80 keep their
outcomes; these rows are what J66's "capacity this month and next month in hours" means.

- **The two months.** *This month* is the calendar month containing the read's today (`ReadScope.Today`: the host
  clock's instant in the company's time zone, or the UTC date for a company without a zone; company-time-zone Z18–Z20,
  Z26). *Next month* is the month after it; December's next month is January of the next year. The record's "unit cost
  today" already uses the same today.
- **Capacity of a month** is the resource's calendar's hours per working day × the month's working days. A working day
  is a working weekday of the calendar that is neither a public holiday of the calendar's holiday set nor one of the
  calendar's non-working days. This is exactly `WorkingCalendars.WorkingHours` over the month (J4, J10). A calendar
  has one number of hours for every working day; there are no hours per weekday.
- **Public holidays** come from the calendar's holiday set (data on the calendar, J1–J5). They are asked of the slot
  `finance.public-holidays` for each year the two months touch (one year, or two when this month is December). Set
  `EE` is answered by `Localization.EE` (`EstonianHolidays`, J3). The holidays come from the set the calendar names,
  not from the pack the company applied: the core never names a set, a company with staff in two countries keeps a
  calendar per country, and the slot answers a set whether or not the company applied that pack.
- **The rule lives once, in Finance.** Finance gains `WorkingCalendars.TryHolidays(CalendarState calendar, DateOnly
  from, DateOnly to, IReadContext reads)`: the public holiday dates of the calendar's set from `from` to `to`, asked of
  the slot year by year; empty for a calendar without a set; **null when the slot answers null for any of those
  years**. The read calls `TryHolidays` and then `WorkingCalendars.WorkingHours` (and `WorkingDays`) with its answer;
  the projects module does not reimplement working days. `WorkingCalendars.Holidays` (which reads an unanswered year
  as no holidays) stays as it is for handlers (open question 24).
- **Not subtracted:** absences, vacations and sick leave (there are no such records yet; *Not in this slice*), time
  already recorded or planned, and working days shortened before holidays (TLS §53(1); the pack has no data for them,
  open question 24). Capacity is what the calendar makes available (open question 23).
- **On the record** (`GET /records/resource/{id}`, MCP `get_record`). `ResourceView` gains three optional trailing
  parameters after `PostingGroup`: `IReadOnlyList<ResourceCapacityView> Capacity`, `string? HolidaySet` and
  `ResourceCapacityProblem? CapacityProblem`.
  - `capacity` ("Capacity" / "Tööaja maht"): two rows, this month first, of
    `ResourceCapacityView(DateOnly From, DateOnly To, int WorkingDays, int PublicHolidays, int CompanyDaysOff, decimal Hours)`:
    - `from` and `to` ("From" / "Alates", "To" / "Kuni"): the month's first and last day;
    - `workingDays` ("Working days" / "Tööpäevad");
    - `publicHolidays` ("Public holidays" / "Riigipühad"): the set's public holidays that fall on a working weekday of
      the calendar, that is, the working days the holidays take away. A holiday on a weekend, or on a weekday the
      calendar does not work, counts 0;
    - `companyDaysOff` ("Company days off" / "Ettevõtte vabad päevad"): the calendar's own non-working days that fall
      on a working weekday that is not a public holiday;
    - `hours` ("Hours" / "Tunnid", scale 2) = hours per day × `workingDays`.

    So the working weekdays of the month = `workingDays` + `publicHolidays` + `companyDaysOff`. When there is a
    problem, `capacity` is an empty list, never null.
  - `holidaySet` ("Holiday set" / "Pühade komplekt"): the calendar's set, or null. It tells a reader whether public
    holidays were subtracted at all.
  - `capacityProblem` ("Capacity not shown" / "Tööaja maht puudub"): null, or
    `enum ResourceCapacityProblem { CalendarNotFound, HolidaysUnavailable }`, serialised `calendar-not-found`
    ("Calendar not found" / "Kalendrit ei leitud") and `holidays-unavailable` ("Public holidays not available" /
    "Riigipühad pole saadaval"), with en and et labels on each member. The record never shows a capacity without the
    holidays its calendar asks for (open question 24).
- **How the read works, in order.**
  1. The resource comes from `scope.State`, as today. No resource → the record is not found, as today.
  2. When committed reads are available (`ReadScope.Committed`, else the state store or the host's services when they
     are the kernel, as the other reads that ask slots do), the calendar record and its holidays (`TryHolidays`) are
     read inside one `ICommittedReads.ReadCommittedAsync`, so the calendar and the holiday answer come from the same
     snapshot (the resource itself was read before, outside it).
  3. Without committed reads, the calendar comes from `scope.State`. Missing → `calendar-not-found`; with a holiday
     set → `holidays-unavailable` (the slot cannot be asked); without a set → capacity, which needs no slot.
  4. With committed reads: a missing calendar → `calendar-not-found`; `TryHolidays` null → `holidays-unavailable`;
     otherwise the two rows.
  5. If the holiday provider or the committed read throws (anything but `OperationCanceledException`, which is
     rethrown), the read logs a warning naming the resource's calendar (and its holiday set when the calendar was
     read) and answers 200 with `holidays-unavailable`, as a failing zone provider never fails a read (Z26) (J93).
     `holidaySet` is the calendar's set when the calendar was read, else null.

  The read writes nothing. The resource list, the lookups and every other record are unchanged.
- **No new decision rule** (#549, ADR 0041). Capacity is not a business decision rule: the company's choices
  (working weekdays, hours per day, holiday set, non-working days) are calendar data it changes with `calendar.update`,
  and the arithmetic is a fixed definition. So there is no slot to bind and no command input to replace (open
  question 27).
- **Web.** The generic record view shows the `capacity` list as it shows Prices, from the generated metadata. There is
  no hand-written UI and no web test.

Given for J81–J93: company EE (Estonian pack, zone `Europe/Tallinn`), calendar STANDARD and R1 as in the test data.
The read's today is 13 Dec 2026 unless a row says otherwise. Calendars: PART4 "Part-time" (Mon–Fri, 4 h, set `EE`),
PART3 "Three days" (Mon, Tue, Wed, 8 h, set `EE`) and NOSET "No holidays" (Mon–Fri, 8 h, no set). Resources: R3 on
PART4, R4 on PART3, R5 on NOSET. The holidays are those `EstonianHolidays` answers (J3). For 2026: 1 Jan, 24 Feb,
3 Apr, 5 Apr, 1 May, 24 May (Sun), 23 Jun, 24 Jun, 20 Aug, 24 Dec (Thu), 25 Dec (Fri) and 26 Dec (Sat). For 2027:
1 Jan (Fri), 24 Feb (Wed), 26 Mar (Fri, Good Friday), 28 Mar (Sun, Easter Sunday), 1 May (Sat), 16 May (Sun,
Pentecost), 23 Jun (Wed), 24 Jun (Thu), 20 Aug (Fri), 24 Dec (Fri), 25 Dec (Sat) and 26 Dec (Sun). A capacity row is
written {from, to, workingDays, publicHolidays, companyDaysOff, hours}.

| # | Given | When | Then |
| --- | --- | --- | --- |
| J81 | R1 on STANDARD | Open its record (`GET /records/resource/{R1's id}`) | `capacity` [{2026-12-01, 2026-12-31, 21, 2, 0, 168.00}, {2027-01-01, 2027-01-31, 20, 1, 0, 160.00}]; `holidaySet` `EE`; `capacityProblem` null. The rest is as J66 (prices, calendar STANDARD, unit cost and unit price today, History), and the record version is unchanged. A blocked R1 shows the same capacity |
| J82 | R1 | Open the record with today 20 Jan 2027; 10 Mar 2027; 15 Jun 2027 | January {2027-01-01, 2027-01-31, 20, 1, 0, 160.00} and February {2027-02-01, 2027-02-28, 19, 1, 0, 152.00} (24 Feb is a Wednesday); March {2027-03-01, 2027-03-31, 22, 1, 0, 176.00} (Good Friday 26 Mar; Easter Sunday is a Sunday) and April {2027-04-01, 2027-04-30, 22, 0, 0, 176.00}; June {2027-06-01, 2027-06-30, 20, 2, 0, 160.00} (23 and 24 Jun) and July {2027-07-01, 2027-07-31, 22, 0, 0, 176.00} |
| J83 | R1 | Holidays on a weekend: open the record with today 15 Apr 2027; then with today 13 Dec 2026 | May 2027 is {2027-05-01, 2027-05-31, 21, 0, 0, 168.00}: 1 May is a Saturday and Pentecost (16 May) a Sunday, so they take nothing away and May equals NOSET's May. December 2026 has `publicHolidays` 2, not 3, because 26 Dec is a Saturday. No substitute day off is added: the pack answers the days and none of them moves |
| J84 | STANDARD with non-working days [31 Dec 2026]; then [24 Dec 2026]; then [27 Dec 2026] | Open R1's record each time | December {…, 20, 2, 1, 160.00} (J4); then {…, 21, 2, 0, 168.00}, because a day that is both a public holiday and a non-working day counts once, as a public holiday; then {…, 21, 2, 0, 168.00}, because 27 Dec is a Sunday |
| J85 | R3 on PART4; R4 on PART3; a Mon–Fri 7.5 h calendar with set `EE` | Open R3's record; R4's with today 20 Jan 2027; the third's | R3: December {…, 21, 2, 0, 84.00}, January {…, 20, 1, 0, 80.00}. R4: January {2027-01-01, 2027-01-31, 12, 0, 0, 96.00} (1 Jan is a Friday, not a PART3 day), February {2027-02-01, 2027-02-28, 11, 1, 0, 88.00} (24 Feb is a Wednesday). The 7.5 h calendar: December 157.50 |
| J86 | J81 | On 13 Dec, `calendar.update` STANDARD hours per day 6 (version 2), then open R1; then `calendar.update` non-working days [28 Dec 2026] (version 3), open; then `resource.update` R1 calendar PART4, open; then `calendar.update` PART4 holiday set null, open | December {…, 21, 2, 0, 126.00} and January {…, 20, 1, 0, 120.00}: both whole months at 6 h, not 8 h up to 12 Dec. R1's record version stays 1. Then December {…, 20, 2, 1, 120.00} (28 Dec is a Monday). Then R1 is version 2 with December 84.00 and January 80.00. Then December {…, 23, 0, 0, 92.00}, January {…, 21, 0, 0, 84.00} and `holidaySet` null. Each change shows on the next read: nothing is rebuilt or cached |
| J87 | R5 on NOSET (as a company without a holiday provider would see it) | Open R5's record | December {…, 23, 0, 0, 184.00}, January {…, 21, 0, 0, 168.00}; `holidaySet` null; `capacityProblem` null. The calendar has no public holidays, so this is that calendar's capacity (J4's 184 h). On a host with no localization module, `calendar.create` with a set is refused `calendar.holiday-set-unknown` (J2), so every calendar is like NOSET. A company that did not apply the Estonian pack, on a host where `Localization.EE` is installed, may still name set `EE` and gets J81 |
| J88 | A test module answers set `T1` for every year up to 2026 and null after; calendar T1CAL (Mon–Fri, 8 h, set `T1`); R6 on it | Open R6's record with today 13 Nov 2026; with today 13 Dec 2026 | 13 Nov: both months (November and December 2026) are shown. 13 Dec: January 2027's holidays are not available, so `capacity` [] and `capacityProblem` `holidays-unavailable`; `holidaySet` `T1`; prices and calendar are shown and the read answers 200. The same holds for a calendar naming `EE` read on a host where `Localization.EE` is no longer installed, and for a read scope without committed reads when the calendar has a set. A calendar without a set needs no slot and is always shown |
| J89 | R1's state names calendar GONE, which has no record (seeded state; no command produces it: calendars cannot be deleted and `resource.create` and `resource.update` check the calendar, J7) | Open R1's record | 200; prices and the other fields as J66; `capacity` []; `capacityProblem` `calendar-not-found`; `holidaySet` null |
| J90 | R1; host clock 2026-12-31 22:30 UTC (already 1 Jan 2027 00:30 in Tallinn); a second company without a zone (as Z19) with the same STANDARD calendar and a resource on it | Open R1's record; open the second company's resource at the same instant; then `company.set-time-zone` `Europe/Tallinn` on the second company and read its resource again | R1 (Tallinn): January {…, 20, 1, 0, 160.00} and February {…, 19, 1, 0, 152.00}. The second company (UTC date 31 Dec): December 168.00 and January 160.00. After setting its zone: January and February, because the read uses the zone at the time of the read (Z20) |
| J91 | Claude over MCP with a token that reads resources | `get_record` resource R1 (as J81); "How many hours does Mari have next month?" | The same values as REST: `capacity`, `holidaySet` and `capacityProblem`, none redacted (numbers, dates and company codes). The generated UI metadata and contracts list the three fields and the row's members with en and et labels, and CI fails if `contracts/` drifts. No new command, query or MCP tool. The agent answers 160 h in January 2027, with public holidays subtracted and absences not. Working days shortened before holidays (TLS §53(1)) are not subtracted either, so the figure is exact for what the pack answers and no more (open question 24) |
| J92 | J81 | Open the record twice at the same today; inspect the resource record's actions and the contract types | The same rows both times. A read writes nothing: no event, record version or audit record. The `resource.update` and `resource.set-price` record actions keep exactly their current prefill maps (`resourceId` `$self`, `name`, `calendarCode`, `roleCode`, `postingGroup`, `expectedVersion` `$version`; and `resourceId` `$self`, `validFrom` `$today`). No command record and no state type (`ResourceState`, `CalendarState`, every `projects.*` state) has a capacity field, so no posting, costing or numbering can depend on it |
| J93 | R1 on STANDARD; a test module on `finance.public-holidays` that throws for set `EE`; separately, committed reads that throw | Open R1's record | 200; prices and the other fields as J66; `capacity` []; `capacityProblem` `holidays-unavailable`; `holidaySet` `EE`; one warning logged naming the calendar STANDARD and the set `EE`. With throwing committed reads the same, except `holidaySet` null when the calendar was not read. A cancelled read is cancelled, not answered |

## Invariants (property-tested)

- Every entry sums to zero; replay rebuilds identical state; every committed entry has one audit record; simulate
  equals execute (the scenario DSL and `KernelProperties.Check`).
- **Never billed twice:** at any time an entry or plan line is invoiced by at most one uncredited invoice; the net of
  the project's uncredited invoices equals the value of what they invoiced; also under retries (same command id)
  and concurrent billing on PostgreSQL.
- The position's unbilled value equals the value of approved, billable, uninvoiced entries; its actual cost the cost
  of approved entries; its invoiced net the project's uncredited invoices' net.
- The balance for `project:{code}`, summed over every WIP account the project ever used, equals the WIP of the
  project's last WIP posting, and all of it sits on that posting's WIP account; when the posting setup moves to other
  accounts, the next WIP posting moves the WIP to them, even for the same as-of date (J55a). Posting WIP again for
  the same as-of date with neither the amount nor the accounts changed changes nothing.
- **The unbilled row is the unbilled work (#286):** a project's unbilled row equals its approved, billable, uninvoiced
  entries; billing up to a date bills exactly those dated on or before it (or refuses `project.nothing-to-bill` when
  there are none); WIP as of a date after every invoice and credit memo equals their value; the row rebuilt from the
  log equals the row kept commit by commit.
- **Capacity is the calendar's working hours (#297):** for any calendar (working weekdays, hours per day, holiday
  set, non-working days) and any today in years the slot answers, each of the record's two capacity rows has `hours` =
  `WorkingCalendars.WorkingHours` over its month with the set's holidays = hours per day × `workingDays`, and
  `workingDays` + `publicHolidays` + `companyDaysOff` = the month's working weekdays. Two reads of the same state at
  the same today give the same rows.
- **The month window (#297):** for any today (the generator stays at years ≤ 9998, so next month always exists), row 1
  runs from the first to the last day of today's month, and row 2 starts the day after row 1 ends and runs to the last
  day of that month: December into January of the next year, February with 28 or 29 days, and 30- and 31-day months
  all hold.
- Retrying a committed command returns its stored result and writes nothing; the "already" checks (already
  invoiced, nothing to bill, already completed, not submitted) never refuse the retry of the command that caused them.

## Not in this slice

- Employee records (a resource links to a sign-in user only), payroll cost, absences and vacations, capacity
  planning and booking (a planning board), shortened working days before holidays.
- Due dates in working days (#61's remaining scope) and calendars for MRP and delivery promises.
- Foreign-currency projects (projects bill in the base currency), price lists, per-resource or per-line revenue
  groups and tax categories, project number series, templates and copying, closing a project, reopening a
  completed milestone, prepayment and advance invoices, grouped invoice lines, partial credit memos.
- WIP at cost, percentage-of-completion revenue for fixed price, G/L posting of time and expense cost, employee
  expense claims, purchase lines assigned to projects.
- Agent billing proposals as queue items (release 1 step 8): the plan and its simulation (J47) are what they will use.
- The budget ledger (project budget lines are kept so they can feed it later).
- Estonian pack defaults for the project posting setup and a default calendar (no pack version change in this slice).

## Open questions (decided here)

1. **Where calendars live.** Finance (`calendar.*`, `setup.admin`), because the design doc lists company calendars
   with master data and #61 serves due dates and MRP too. Holidays through a chained slot answering a holiday set
   per year, like the exchange-rate calendars (`finance.exchange-rate-calendar`); `Localization.EE` ships the Estonian
   public holidays (Pühade ja tähtpäevade seaduse §2: 12 days, two of them Easter-relative plus Pentecost), because
   capacity is wrong without them.
2. **One module `projects`** for resources, projects, entries, billing and WIP. Contract prefixes name the record:
   `resource.*`, `project.*`, `project-entry.*`; new scopes `resource.write`, `project.write`, `project.post`,
   `time.write`, `time.approve` (approval separate so a role can record without approving).
3. **WIP method.** The design doc requires project WIP in the G/L ("the project WIP total must equal the WIP accounts")
   and a WIP effect for billing proposals, but names no method. Chosen: *sales value of earned, unbilled work*,
   posted periodically by `project.post-wip` as a close step with a preview (design doc, Accountant's close
   workbench), as the change since the last posting. It equals the migration's "unbilled hours and value per
   project" reconciliation, is exact to the cent and needs no estimate. Fixed price earns by plan line date and
   milestones by completion date. WIP at cost and percentage of completion are later methods. The project is the
   WIP line's party (`project:{code}`) so the per-project balance is explainable from the ledger without requiring a
   dimension. The as-of date may not go back (J59), so the WIP history is monotone.
4. **Billing through sales.** The project commands run `sales.post-invoice` as a follow-up step (sync reactor)
   instead of carrying project fields on the sales command: the sales contract stays as it is, the project module
   decides amounts (a caller cannot change an entry's price on the way), and one plan keeps invoice and "invoiced"
   marks atomic. Credit memos are the existing `sales.post-credit-memo`; the project module contributes to it.
5. **One invoice line per entry.** Grouping entries into one line would make the invoice's rounded line amount differ
   from the sum of the entries' rounded values (e.g. 3 × 0.33 h × 85.50), breaking "unbilled value = what is billed".
6. **Prices fixed at recording.** An entry keeps the unit cost and price of the day it was recorded for; later
   price changes do not reprice it (the person approving sees the amounts that will be billed).
7. **Tax point of a project invoice** is its supply date: `upTo` (the billing period's end) for time and materials,
   the plan line date for fixed price, the completion date for milestones (#76, compliance tab KMS §11(4) and the
   milestone question). Plan lines with different dates cannot share an invoice (J48).
8. **Who may approve.** Only a person (`ActorKind.Person`, from the session), as for vendor bank accounts; agents
   and integrations may record, reject and reverse. Approving one's own time is allowed in this slice; four-eyes
   waits for the policy engine (#32).
9. **The project's product posting group and tax category** decide every invoice line's revenue account and VAT.
   When #268 (VAT category from the product posting group) lands, the tax category may become optional and default
   from the group; the tests name it explicitly.
10. **No pack change.** WIP accounts and the calendar are company choices made by commands (and by the demo plan on
    dev), so this stream does not take a pack version while e-invoicing and #268 change the pack. Pack defaults are a
    follow-up.
11. **Errors** are typed constants (`ProjectErrors`, and calendar codes in `FinanceErrors`); their `[Text]` /
    `[NextStep]` texts in en and et follow #272's pattern once it is on main.
12. **How the billing step finds its project** (implementer, 1 Dec). A billing command records what it bills as
    `project.billing-requested` on its own stream (`projects.billing/{company}:{sales step id}`, the sales step's id
    derived from the billing command's id); a sync reactor turns it into the `sales.post-invoice` step, and the projects
    module's contributor to that step reads the request by the step's id and marks the entries or plan lines invoiced
    with the drawn number. A credit memo finds the project through the synchronous projection `projects.invoice` (by
    invoice number, folded from `project.invoiced`). The sales contract stays unchanged. Kernel support (multi-event
    projections that see the entry's state, retries that return follow-up steps) is ADR 0017.
13. **The 24-hour day** (J23) counts the resource's submitted and approved time entries of the day across projects;
    rejected and reversed entries do not count (a reversed entry is taken out of the project like a rejected one).
14. **New error codes**: `project.plan-line-code-invalid` (`billingPlan[i].code`, a plan line code that is not a code)
    and `project.invoice-mismatch` (a defect guard: the posted invoice's net differs from the value billed; nothing is
    marked). An empty `entryIds` list on `project.invoice-time-and-expenses` is `project-entry.entries-required`.
15. **Capacity on the resource record** (J66; #297). First deferred (#194 item 77) because record reads could not ask
    the holiday slot, and capacity without the public holidays would be wrong. That reason no longer holds: every record
    read now has committed reads over the module catalog (`ReadScope.Committed`, `ICommittedReads`, seller-master-data
    decision 14), which the inventory setup warnings, the stock ledger's document links and planning's rate calendars
    already use to ask slots. The record now shows it, computed on read (§12, J81–J93, open questions 21–27). J10 is
    unchanged.
16. **Entry indexes (#286, test author, 1 Dec; choice by the orchestrator: per project plus per entry).** The
    per-project full index `projects.entries` is retired. Billing (up to a date) and WIP read the project's *unbilled*
    row `projects.unbilled/{company}:{code}` (`ProjectUnbilledEntries`: approved, billable, uninvoiced entries as
    `ProjectEntrySummary`), which shrinks when entries are billed and grows back when an invoice is credited. Decisions
    on one entry (approve, reject, reverse, bill named entries, credit) read that entry's own stream, the per-entry row.
    Not per billing period: billing filters by `upTo`, not by month, and a month row would still be read whole by a
    billing up to its end. Recording a submitted entry changes no row that billing, WIP or another recording reads, so
    J72–J73 commit without reruns (the kernel's read-set check; rows only folded into, such as the position, serialise
    under their lock but are not reread). Left to the implementer, as long as no row grows with the project's history:
    how WIP finds entries invoiced after its as-of date (J56; e.g. the ledger's invoices and those entries' streams),
    and how J16 finds a task in use (e.g. a small per-task row). Existing databases fold the new category from the log
    on first start (#271); stale `projects.entries` rows are left unread.
    **Implemented (#286, implementer, 1 Dec).** The unbilled row is folded only from approval, reversal, invoicing and
    crediting (not from recording or rejecting a submitted entry), so recording time never bumps a row billing, WIP or
    approval reads. *J16:* a per-task row `projects.task-use/{company}:{project}:{task}` (`ProjectTaskUse`, a count of
    the entries ever recorded on the task, rejected and reversed ones included), folded from recording; removing a task
    reads only the rows of the tasks removed. A count, not a list, so it does not grow. *J56 (WIP as of D):* the work
    counted is the unbilled row's entries dated on or before D, plus the entries of the uncredited invoices posted after
    D (from the ledger's invoices, their `projects.invoice` links and those entries' streams), minus the work of the
    invoices posted on or before D and credited after D. **WIP is the state as of D (orchestrator, 1 Dec): an invoice
    posted on or before D counts as invoiced even if a credit memo after D credits it**; plan lines follow the same rule.
    For that the ledger keeps its invoices' credit memos with their posting dates (`ProjectLedgerState.Credits`),
    always built from the log: an empty list when there are none, never a null "stored before #286" fallback
    (orchestrator, 1 Dec, after review). **Deploying #286 requires rebuilding the projections** (the ledger's credits,
    the unbilled and task-use rows); there is no deployed data yet. A rebuilt ledger equals the one folded commit by
    commit and gives the same WIP. Only the links and entries of invoices after D or credited after D are read, so WIP reads stay as small
    as the billing activity around D; the ledger's invoice list grows with invoices, not entries.
    **Upgrade (orchestrator, 1 Dec, after review).** When a synchronous projection category is no longer registered
    (here `projects.entries`), the kernel's first-use build removes its stored rows as well as its registration, so the
    stored state of an upgraded database equals the state replayed from its log. **The unbilled row's entries** keep
    the entry id, kind, task, date, billable flag, quantity, cost and value; status, invoice number and invoice date are
    dropped (always Approved, none, none). **WIP as of D, oracle (property-tested):** the value of approved, billable
    entries dated on or before D, and of fixed-price plan lines dated and milestones completed on or before D, that no
    invoice posted on or before D bills unless a credit memo posted on or before D credits that invoice.
17. **Edit sends whole lists (#352, test author, 2 Dec).** `project.update` keeps a list that is left out and replaces
    one that is given (an empty list clears it), as the command says. A form cannot leave a grid out: it sends an empty
    grid as an empty list. So *Edit* prefills every list and both dates from the record (J76) and the form sends them
    whole; an update whose lists and dates equal the stored ones (by value, whatever the decimal scale) saves nothing
    (J15, J78), and the locks of J16 and J17 apply only to what actually changes. The record carries the lists in the
    command's line shapes (J75) so the prefill copies them by name, as the quote's *Create invoice* copies its lines.
18. **Dimensions are shown as codes** in the update form, as on the create form: the command takes dimension and value
    codes and there is no dimension lookup yet. The resource is a reference with a lookup, so it is shown by name.
    Names for dimensions need a dimension lookup (follow-up, not #352).
19. **Headings on the update form (#352).** The create form's headings are the section titles of its designed form
    view (`project.create`); a generated form shows a grid's label only as a hidden table caption. The same rule for
    the update form is therefore a designed form view for `project.update` with the same sections and titles (J80),
    not a change to how every generated form renders grids (that would also touch contract, journal and other forms;
    a separate decision if wanted).
20. **Other Edit actions with line lists.** `contract.update` (*Change* on a contract) has the same gap: it prefills
    only `code`, `description` and `expectedVersion` while the command takes `lines`, `endDate`, `reference` and
    `billFrom`. Recommendation: a follow-up issue with its own rows in the contracts spec; not in #352.
21. **Capacity is computed on read, not kept in a read model (#297, orchestrator, 13 Dec).** Two ways were weighed:
    the record read asks the holiday slot over committed reads, or a read model keeps working hours per resource and
    month. Computing on read is chosen, for five reasons.
    - *Determinism.* The figure is a pure function of four things: the resource's and the calendar's versions, the
      installed pack's holiday answer and the read's today. The same inputs give the same rows. The figure is shown,
      never decided on (J92); design rule 2 covers posting, costing, numbering and close. A read model would have to
      call the slot inside a fold. Holidays are pack code, not events, so a projection rebuilt after a pack update
      could differ from the one folded before it, which breaks "replaying events rebuilds identical state".
    - *The read's today.* "This month" moves with the clock. A projection has no clock (design rule 2). It would have
      to hold every month of every resource, or a timed job would have to write rows outside a command (design
      rule 1). On read, `ReadScope.Today` is simply used.
    - *The company time zone.* `ReadScope.Today` is already the date in the company's zone, read per request
      (Z18–Z20, Z39). A read model keyed by month would fix a zone, and a change of zone would need a rebuild.
    - *Changes show at once.* A calendar update, a resource moved to another calendar (J86), a pack update with new
      holiday data and a change of zone (J90) all show on the next read. A read model would have to pass a calendar
      change on to every resource on that calendar and every month, and would miss pack updates until rebuilt.
    - *Cost.* Two months are at most 62 day checks, one calendar read and one or two slot asks per record read, so
      there is nothing to precompute. Capacity for many resources over long ranges (a list or a planning board) may
      need a read model later. That is a separate decision (open question 26).
22. **A committed read, not a rule session (#297).** `ReadScope.Rules` opens sessions for *decision rules*: slots
    whose requests implement `IRuleRequest` and that a company binds to a provider (rule-bindings §3).
    `finance.public-holidays` is a chained slot for country data. It is not a decision rule and should not become
    one, because slots that encode law are never bindable (rule-bindings decision 14). The read asks it through
    `ICommittedReads`, which runs the same providers in the same order as a handler's `reads.Provide`, as the
    inventory setup warnings do. No kernel change is needed.
23. **Absences are not subtracted (#297).** None exist yet (employee records, absences and vacations are *Not in this
    slice*). When they come, they get a figure of their own next to capacity, for example "available", so `capacity`
    keeps its meaning and J81–J93 stay true. Absences can be health data (sick leave), so that figure needs its own
    privacy review before agents see it. Working days shortened before holidays are not subtracted either (open
    question 24).
24. **No capacity rather than a wrong one (#297).** The calendar may name a set for which the slot answers null in a
    year the two months touch. Then the record shows no capacity and `holidays-unavailable` (J88), because capacity
    without the holidays would be wrong (open question 15). A missing calendar gives `calendar-not-found` (J89).
    A provider or committed read that throws gives `holidays-unavailable` too, with a logged warning (J93). Either
    way the record itself still opens. The read uses the new `WorkingCalendars.TryHolidays`, which returns null for an
    unanswered year; handlers keep `WorkingCalendars.Holidays`, which treats an unanswered set as having no holidays.
    No handler uses capacity today. One that does should refuse in the same case (follow-up, not #297).
    - *Null for a year without data.* The slot's documentation will say that a provider may answer null for a year it
      has no data for, not only for a set it does not know. The implementation updates the slot's doc comment in
      `Calendars.cs` (the `PublicHolidays` declaration) and the comment on `CalendarHandlers.ProbeYear`, which today
      says a provider answers its set for every year or for none.
    - *Exact for what the pack answers, and no more.* Working days shortened before holidays (TLS §53(1)) are not
      subtracted: the pack answers holiday dates only. So the figure is exact for what the pack answers; for an
      Estonian calendar it is a few hours high in the months with such days (J91). Known follow-up: a pack slot that
      answers shortened hours per date, which `WorkingHours` would then subtract.
25. **Whole months, at the calendar as it is now (#297).** A calendar (J5) and a resource's choice of calendar (J9)
    have no valid-from date. A change in mid-month therefore applies to the whole of both months on the next read
    (J86). The History of the calendar and of the resource show when it changed. Calendars with dated versions would
    be a follow-up, if capacity should be split at the date of a change.
26. **Only the record, and only two months (#297).** #297 does not cover capacity on the resource list, a capacity
    query over any range (for agents or a planning board) or capacity per project. An agent reads the two months from
    the record (J91). A range query is a follow-up with its own rows.
27. **Capacity adds no decision rule (#297; #549, ADR 0041).** Every business decision rule names a slot and a
    built-in default. Capacity is not one: what the company chooses (working weekdays, hours per day, holiday set,
    non-working days) is calendar data it changes with `calendar.update`, and the arithmetic is a fixed definition
    (`WorkingHours`). The holiday set's answer is country data (open question 22). So there is nothing to bind.
