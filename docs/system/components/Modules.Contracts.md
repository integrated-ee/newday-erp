# Contracts (`src/NewDay.Modules.Contracts`)

> Recurring customer contracts and their invoicing. A contract holds lines and a billing interval; a billing run
> (usually on a schedule) posts one sales invoice per due billing period through the existing `sales.post-invoice`.
> The module does not price, tax, number or post anything itself: the sales engine does that in follow-up steps of the
> same plan. People use it through the web forms, agents through MCP, and the scheduler runs `contract.run-billing`.
> Depends on Finance (company, currencies, posting groups, tax categories, dimensions, period calendar) and Sales
> (customers, `PostSalesInvoice`, `PostSalesCreditMemo`). Country-neutral; Sales and Finance do not know it. A
> scheduled run over all contracts is pre-checked, so one refused contract is left out and shown in the home queue
> instead of stopping the company's billing (spec §9, #304); for that it also uses the host (`NewDay.Host`,
> `IHostedModule`) and the contracts surface (`NewDay.Contracts`, `IQueueSource`).

**Specs:** [slice-4/contracts.md](../../specs/slice-4/contracts.md) (scenarios C1–C49; §9, C50–C70: a refused contract
does not stop the billing run).
**ADRs:** [0021 contract directory and billing steps](../../adr/0021-contract-directory-and-billing-steps.md),
[0006 master data](../../adr/0006-master-data-projections-simulate.md) (versioned records publish no events),
[0017 follow-up steps](../../adr/0017-multi-event-projections-and-follow-up-retries.md).
**Reference:** [commands and events](../reference/contracts.md) (generated).

## Concepts

- **Contract** — versioned record: code, customer, description, start date, optional end date, interval, timing,
  currency, optional reference, lines, indexations, optional bill-from.
- **Contract code** — 1–20 of `A–Z 0–9 . - _` (`^[A-Z0-9._-]{1,20}$`), unique per company.
- **Billing interval** — `Monthly`, `Quarterly`, `Yearly` (1, 3 or 12 months per period).
- **Billing period** — period *k* (from 0) runs from `start.AddMonths(k × m)` to the day before
  `start.AddMonths((k + 1) × m)`, always counted from the original start (`ContractPeriods.Period`). `AddMonths` clamps,
  so a 31 Jan start gives 28 Feb, then 31 Mar.
- **Billing timing** — `InAdvance` (due on the period start) or `InArrears` (due on the period end).
- **Bill-from** — the first period to bill, for a contract billed elsewhere until then; null means the start date.
- **Indexation** — from a period start on, every unit price changes by a percent; applied in date order, each step
  rounded half away from zero to the currency's precision (`ContractPricing.UnitPrice`).
- **Billing ledger** — per contract, every period invoice in the order invoiced, with the credit memo that credited it.
- **Billing run** — `contract.run-billing` for one billing date: bills every due, never-invoiced period, at most 50,
  chosen round by round (every contract's oldest due period first).
- **Refused contract** — a contract whose single-contract run the scheduled input's pre-check found refused (e.g. a
  blocked customer, a missing exchange rate). The scheduled run leaves it out, records `contract.billing-refused` for
  its oldest due period and bills the rest (spec §9).
- **Open refusal** — from a contract's `contract.billing-refused` until that period is invoiced or a `contract.update`
  makes it no longer the first period to bill; shown on the record (`BillingProblem`) and as one home queue item.

## Streams and state

All keys start with the company id (`{company}:…`).

| Stream / record | Kind | State | Fed by |
|---|---|---|---|
| `contracts.contract/{company}:{code}` | versioned record | `ContractState` (version = record version) | `contract.create`, `contract.update`, `contract.index-prices` |
| `contracts.directory/{company}` | event stream | `ContractDirectoryState` (codes in creation order) | `contract.created` |
| `contracts.billing/{company}:{code}` | event stream | `ContractBillingState` (list of `ContractBilledPeriod`; a re-billed period appears twice; `Refusal`, the open refusal or null) | `contract.period-invoiced`, `contract.period-credited`, `contract.billing-refused`, `contract.billing-refusal-cleared` |
| `contracts.run/{company}:{yyyy-MM-dd}` | event stream | `ContractBillingRunsState` (runs of that billing date that billed or refused something) | `contract.billing-run-completed` |
| read model `contract.billing-refusals`, rows `{company N}\|{code}` | async read model | `ContractBillingRefusalRow` (refused period, creation time of the open streak, latest first error) | `contract.billing-refused`, `contract.period-invoiced`, `contract.billing-refusal-cleared` |
| `contracts.request/{company}:{salesCommandId}` | event stream | `ContractBillingRequestState` (the request) | `contract.billing-requested` |
| `contracts.invoice/{company}:{escaped invoiceNo}` | sync projection | `ContractInvoiceLink` (invoice → contract, period start) | `contract.period-invoiced` |

The directory exists because a handler cannot list a record category and versioned records publish no events
(ADR 0021 item 1). A contract created while a run decides makes the run rerun (read set), so none is missed. Spec C1
said create emits no event; the code emits `contract.created` (spec open question 13, ADR 0021).

## Commands

### Master data

| Command | What it does | Main errors | Writes |
|---|---|---|---|
| `contract.create` | Version 1 of the record. Currency defaults to the company's base currency. Customer, start, interval, timing and currency are fixed afterwards. | `finance.company-not-found`, `contract.code-invalid`, `contract.exists`, `contract.description-required`, `sales.customer-not-found`, line errors (below), `finance.currency-not-found`, `contract.end-date-invalid`, `contract.end-date-not-period-end`, `contract.bill-from-not-period-start`, `contract.first-period-not-open` | record + `contract.created` into the directory |
| `contract.update` | Changes description, lines, end date, reference, bill-from. A member left out keeps its value; `Optional` null clears end date, reference, bill-from. No change → nothing saved. When the contract has an open billing refusal whose period is no longer its first period to bill (`ContractRules.FirstToBill`: the oldest never-invoiced period from bill-from, within the end date), it also emits `contract.billing-refusal-cleared` (C64). | `contract.not-found`, `contract.version-conflict` (`expectedVersion`), `contract.description-required`, line errors, end-date errors, `contract.end-date-billed` (an uncredited invoiced period ends after the new end date; suggests `sales.post-credit-memo`), bill-from errors (checked only when bill-from is given and differs from the stored one: open question 15, [ADR 0061](../../adr/0061-update-handlers-check-changed-lines.md)) | new record version (+ `contract.billing-refusal-cleared` into the billing ledger) |
| `contract.index-prices` | Adds an indexation (new record version), kept sorted by effective-from. | `contract.not-found`, `contract.index-percent-invalid` (must be > −100, ≤ 100, ≠ 0, ≤ 4 decimals), `contract.index-date-not-period-start`, `contract.index-date-billed` (an uncredited invoice exists for a period from that date on), `contract.index-exists` (one per date) | new record version |

Line checks (`ContractRules.CheckLines`, spec C2): at least one line (`contract.lines-required`); description
(`contract.line-description-required`); quantity > 0 with ≤ 6 decimals (`contract.line-quantity-invalid`); unit price
≥ 0 with ≤ 6 decimals (`contract.line-unit-price-invalid`); product posting group exists
(`finance.posting-group-not-found`); tax category, if given, exists (`finance.tax-category-not-found`); dimensions
resolve (`DimensionSets.Resolve`).

`contract.first-period-not-open`: the first period to bill (starting on bill-from, else period 0) ends before the start
of the company's first non-closed accounting period (from `Periods.Calendar`). Reported on `billFrom` when given, else
`startDate` (spec C42–C44).

None of these post to the ledger. Corrections are by a new version (`contract.update`); an indexation has no
compensating command (it can only be added before any period from its date is invoiced).

### Billing

| Command | What it does | Main errors |
|---|---|---|
| `contract.run-billing` | For one contract (`contractCode`) or every contract in the directory: collects each period due on or before `billingDate`, starting at bill-from, that was **never** invoiced (credited periods are skipped, open question 9; `ContractRules.DuePeriods`). With something due it first checks the billing date's accounting period for `sales.post-invoice` once and refuses on `billingDate` (C15, C67). It leaves out the contracts listed in the server-filled `refused`, selects at most `ContractsModule.MaxPeriodsPerRun` = 50 of the rest round by round (see below) and bills them ordered by due date, code (ordinal), period start. Emits one `contract.billing-requested` per period, one `contract.billing-refused` (and a warning) per listed contract with a due period, and `contract.billing-run-completed` {invoiced, remaining, refused}. Nothing billed or refused → accepted, no events. | `contract.not-found` (`contractCode`), `period.closed` / `period.soft-closed` / `period.not-open` (`billingDate`), `contract.refused-list-scheduler-only` (`refused`) |
| `contract.bill-period` | Bills one period now: before it is due, or again after its invoice was credited. The only way a credited period is billed again. | `contract.not-found`, `contract.period-not-found`, `contract.period-before-bill-from`, `contract.period-already-invoiced` (suggests `sales.post-credit-memo`) |

How a requested period becomes an invoice (ADR 0021 item 2, same pattern as Projects billing):

1. The handler emits `contract.billing-requested` into `contracts.request/{company}:{salesCommandId}`. The sales step's
   command id is a reserved derived id: `DerivedIds.For(tenant, "contract-run-invoice", company, commandId, code,
   periodStart)` for a run, `DerivedIds.For(tenant, "contract-period-invoice", company, commandId)` for
   `contract.bill-period`.
2. `BillingHandlers.Reactor` (an `ISyncReactor<ContractBillingRequested>`) returns `PostSalesInvoice` as the next step of
   the same plan: customer, posting date = billing date, the request's lines, currency, reference = contract reference
   or else its code, supply date = period end only when the period has ended by the billing date (else null). Due and
   document dates are left to sales.
3. Each invoice line is the contract line with ` (yyyy-MM-dd – yyyy-MM-dd)` appended to the description and the unit
   price indexed for the period start; dimensions copied when present.
4. `InvoiceContributor` (`IContributor<PostSalesInvoice>`) runs inside that step: only for a reserved derived command
   id with a matching request, it emits `contract.period-invoiced` {code, period, invoice no., net, currency} into the
   billing ledger. If the ledger already holds an uncredited invoice for that period, it refuses
   `contract.period-already-invoiced` — so two requests for one period in one plan, or a run racing `bill-period`, never
   bill twice (C48).
5. If any step is refused, nothing of the plan is kept and no number is drawn.

### A refused contract does not stop the billing run (spec §9, #304)

A run over all contracts is one atomic plan, so one refused invoice used to refuse the whole occurrence. The scheduled
input now pre-checks it:

1. **Pre-check** (`ContractBillingInput`, outside the deterministic core). For a step without `contractCode`, built
   with a kernel and given committed state, it reads the billing date's period first; if `sales.post-invoice` may not
   post on it, it simulates nothing (the run refuses, C67). Otherwise it walks the contracts with a due period never
   invoiced, by the due date of the oldest such period, then code, and simulates `contract.run-billing` for each one
   alone, as the schedule's principal, with the derived id `DerivedIds.For(tenant, "contract-precheck", company,
   schedule, occurrence, step, code)`. It never writes. The walk stops after 50 passed or 50 refused, and at the
   first refusal with a plan-level code (`policy.*`, `auth.*`, `feature.not-enabled`, `company.archived`): such a
   refusal would refuse every other contract alike, so the input returns the list collected so far (null if empty)
   and the occurrence meets the gate itself.
2. **The list.** A refused contract goes into `refused` as a `ContractRefusal` {code, errors}, each error a
   `BillingError` {code, field, rule, args, suggested command}: the message and the suggestion's reason are dropped,
   because they may name the customer. A plan-level refusal is not listed: the occurrence meets it as before. With no refusal, `refused` stays null and the command reads (and fingerprints) as before.
3. **Systemic refusal.** If at least 10 contracts were checked and every one was refused with the same first error
   code (never a plan-level one), the input returns that error (field `steps[i].arguments`, extra arg `contracts`,
   the suggestion's command with a neutral reason) and the occurrence is Refused (C58), instead of one queue item per
   contract.
4. **The run** leaves the listed contracts out and records `contract.billing-refused` {code, oldest due period, billing
   date, errors} on each one's billing ledger, plus the warning `contract.period-not-billed` (`contract`,
   `periodStart`, `error`). An entry with nothing due, or an unknown code, is ignored. With 50 entries the walk stopped
   early, so the run bills only contracts before the last listed one in the walk order. `remaining` counts the due
   periods of contracts not listed that it did not bill; `refused` counts the refusals recorded (null when none). It
   stays one plan, and simulate equals commit for the same `refused` (C51).
5. **Only the scheduler fills `refused`.** It is `[ServerFilled]`: in no generated contract, and the command reader
   refuses a payload naming it (`contract.invalid-payload`, rule `server-filled`). In process, a non-empty list is
   accepted only on a kernel-derived command id (`DerivedIds.IsReserved`, as the scheduler's step ids are) without
   `contractCode`; else `contract.refused-list-scheduler-only` with rule `refused-list-from-scheduler`. More than 50
   entries, two for one code or an entry without errors: rule `refused-list-invalid`. The module declares
   `ScheduledInput<RunContractBilling>(BillingDate, Refused)`, so the input always overwrites it.
6. **Races.** A listed contract fixed before the commit is not billed that day; its refusal is recorded as listed
   (C62). A contract that passed but is refused at commit refuses the whole occurrence, as before (C63). A refusal
   that only appears together with other steps of the plan does the same (known limit: each contract is simulated
   alone).

**Fair use of the 50 periods** (`BillingHandlers.Select`, a fixed rule, not a slot): round 1 takes every contract's
oldest due period, round 2 every second oldest, and so on, each round by due date then code, until 50. A backlog of one
contract takes one slot per round, so current contracts do not wait behind it (C55). This applies to every run, also
one a person submits.

Ledger postings are those of `sales.post-invoice` (see [Modules.Sales](Modules.Sales.md)); the module adds none. The
compensating action is `sales.post-credit-memo` on the invoice: `CreditContributor` (`IContributor<PostSalesCreditMemo>`)
looks the credited invoice up in `contracts.invoice/…` and emits `contract.period-credited` into that contract's
billing ledger. The credited period is then billed again only with `contract.bill-period`. A partial credit memo (with
`lines`, orders S4) of a contract invoice is refused `contract.partial-credit-not-allowed`.

## Events

| Event | Consumer |
|---|---|
| `contract.created` | directory fold (read by `contract.run-billing` without a contract code) |
| `contract.billing-requested` | `BillingHandlers.Reactor` → `sales.post-invoice`; request fold read by `InvoiceContributor` |
| `contract.period-invoiced` | billing ledger fold; sync projection `contracts.invoice/…` (used by `CreditContributor`) |
| `contract.period-credited` | billing ledger fold (marks the invoice credited) |
| `contract.billing-run-completed` | run fold only; no other consumer. The optional `refused` is left out of the JSON while null, so stored events read as before |
| `contract.billing-refused` | billing ledger fold (opens or updates the open refusal: earliest and largest billing date, latest errors); read model `contract.billing-refusals` |
| `contract.billing-refusal-cleared` | billing ledger fold and read model (close the open refusal) |

## Read side

- **Record `contract`** (`/records/contract/{code}`, `ContractView`): the contract with customer name, interval and
  timing in kebab case, bill-from ("Bill from", null when billing starts with the first period), lines, indexations
  and the billing ledger (`Periods`, linking invoice and credit memo). History
  on. `BillingProblem` (`ContractBillingProblemView`, "Billing problem"): the open refusal's period, first and latest
  billing date and errors (code, field, rule, args, suggested command), null without one. Its `Errors` carry
  `[StoredErrors]`, so the UI metadata types `billingProblem` as an `object` with its fields and the errors as lines with
  hint `storedErrors`; the web shows the refusal above the details with each error's catalogue text and next step,
  filled from its args in the reader's language, and the period and dates (#748, spec C54 and C68's record parts). A
  line (`ContractLineView`) carries every member `contract.update`'s line takes, its dimensions too (hidden on the record).
  Record actions: `contract.update` (*Change*, #358: pre-filled code, description, the lines with their dimensions, end
  date, reference, bill-from and expected version, so saving it unchanged saves nothing; a bill-from sent back as stored
  is not checked again, so a first period closed since does not refuse an Edit that never touched it, CE5, CE7),
  `contract.index-prices`, `contract.bill-period` (billing date = today).
- **Home queue** (`GET /queue`, MCP `get_queue`): `ContractBillingQueueSource`, an `IQueueSource` registered by the
  module's `IHostedModule.AddServices`, gives one item per contract with an open refusal from the read model
  `contract.billing-refusals` (so it shows a refusal once the projector has run): id `contract-billing:{code}`, title
  `Contract {code} not billed: {the first error's English catalogue text, filled from its args}` (dates in ISO form),
  command = the error's suggested command, else `contract.update`, actor `system` "Contract billing", created at the
  commit time of the first refusal of the open streak, status `waiting`. Items are English on purpose, as email's are.
- **Query `contract.list`** (`ContractListRow`): all contract records of the company (cap 5000 rows), filter
  `customerId`, `interval`, `startDate` range; search code, description, customer name; default order code (ordinal).
  Customer names read from the sales customer records.
- **Lookup `contract`**: code + description, ordered by code.
- **Views:** grid `contract.list` (section "Projects and services", nav order 40), form `contract.create` ("New
  contract": code, customer, description, start date, interval, timing, end date, currency, reference, bill-from, then
  the lines under "Lines") and form `contract.update` ("Change contract", #358: code, description, end date, reference
  and bill-from, then the lines under the create form's "Lines" heading; no expected version, the Edit action fills it
  in with the rest).

## Extension points

- **Fills:** `IScheduledInput` `ContractBillingInput` (registered in `NewDay.Server/ServerApp.cs` with a kernel factory,
  called at the first pre-check) — for a `contract.run-billing` step it sets `BillingDate` to the occurrence's date in
  the schedule's time zone, always overriding the stored argument (open question 12), keeps the contract code, and for
  a run over all contracts fills `Refused` from the pre-check above (null for a run for one contract, and without a
  kernel or committed state). The module declares `ScheduledInput<RunContractBilling>(BillingDate, Refused)`.
- **Fills:** `IQueueSource` `ContractBillingQueueSource` (through `IHostedModule`, as Documents registers email's).
- **Fills:** contributors to `sales.post-invoice` and `sales.post-credit-memo` (above); validators on
  `schedule.create` and `schedule.update` (`OneBillingRunPerSchedule`: refuses a second `contract.run-billing` step,
  `contract.run-billing-once-per-schedule` on `steps[i].command`, because one run can take 52 steps and a plan is capped (250 steps, ADR 0032),
  spec C45).
- **Declares:** none. A localization cannot change contract billing. The round-by-round choice of the 50 periods is a
  throughput limit, not a business decision, so it is no slot (spec §9 decision 5).

## Workers and integrations

No worker of its own. Billing runs through the kernel scheduler: a schedule with one `contract.run-billing` step runs
each occurrence as the schedule's principal (spec C28–C33); the occurrence's plan holds the run, up to 50
`sales.post-invoice` steps and `schedule.record-run` (C46). A plan of two runs with 101 due periods is refused
`kernel.invalid-plan` (C47).

## Invariants

| Invariant | Proved by |
|---|---|
| A period is invoiced at most once while uncredited, also under concurrency | `ContractPostgresTests.C35_*`, `C48_bill_period_racing_a_run…`, contributor check |
| Runs never bill a credited period again | `ContractPropertyTests.Runs_never_bill_a_credited_period_again`, `C49_a_credit_memo_racing_a_run…` |
| Billing keeps every contract invariant over random command sequences | `ContractPropertyTests.Billing_keeps_every_contract_invariant_over_random_sequences` |
| A later run never bills less; running twice changes nothing | `ContractPropertyTests.A_run_on_a_date_after_another_never_bills_less_and_running_twice_changes_nothing` |
| Invoice numbers stay gapless under concurrent runs | `C35_concurrent_runs_of_many_contracts_keep_invoice_numbers_gapless…` |
| Retries with the same command id return the stored result | `ContractRetryTests.C34_*` |
| Postgres and in-memory kernels agree | `C36_the_contract_scenarios_agree_on_postgres_and_in_memory` |
| Periods and bill-from rules | `ContractPeriodTests`, `BillFromAndStepBudgetTests`, `IndexationTests`, `BillingRunTests`, `ScheduledBillingTests` |
| The pre-check never refuses an occurrence for one contract except systemically, and every billed or listed contract was simulated | `RefusalPropertyTests.The_pre_check_never_refuses_the_occurrence_for_a_contract…` |
| A run bills no listed contract, records each listed one with a due period once, numbers stay gapless, simulate equals execute | `RefusalPropertyTests.A_run_bills_no_listed_contract…` |
| With the same list the billed contracts come out as if the listed ones were not due | `RefusalPropertyTests.With_the_same_list…` |
| One queue item per contract while it has an open refusal | `ContractBillingRefusalHostTests.A_contract_has_exactly_one_queue_item…` |
| Two workers on one occurrence commit one plan and one refusal | `RefusedContractPostgresTests.C65_*` |
| Edit (the record's `contract.update` prefill) saved unchanged saves nothing and keeps every line's dimensions; an untouched bill-from does not refuse it | `ContractEditTests` (CE1–CE5), `ContractEditContractTests`, web `contractEdit.test.tsx` (CE-W1–CE-W6, #358) |
| The record shows bill-from and Edit prefills it; a bill-from given as stored is treated as left out: not checked again (also when its period is closed since, or the new end date falls before it: nothing is billed), a changed or cleared one is | `ContractEditBillFromTests` (CE6–CE8), web `contractBillFrom.test.tsx` (CE-W7–CE-W10; ADR 0061) |

## Person texts (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md). Contract billing never sets `personText` on the invoice lines it posts (proved by the contract property
tests, IL19e).

## Known limits and follow-ups

- No link to Projects billing yet (spec "Issues": #77, #291).
- One run invoices at most 50 periods; the rest wait for the next run (`remaining` in `contract.billing-run-completed`).
- The pre-check simulates each contract alone; a refusal that only appears in combination with the plan's other steps
  still refuses the whole occurrence. The schedule's stored scopes are not visible to the input, so a scope problem
  also still refuses the whole occurrence.
- A refused occurrence gets no queue item of its own (#740); `schedule.run-recorded` still stores full error messages
  (#741). The directory is a write hot spot and a run reads every contract (#742).
- A credited period is never re-billed by a run, only by a person with `contract.bill-period` (open question 9).
- `contract.update` checks every line it is given against today's master data (product group, tax category,
  dimension values), also lines sent back as stored; projects check only changed lines since #360 (ADR 0061). No
  command erases those today, so an unchanged Edit is not refused for them yet. Follow-up: #849 (the matching needs a
  value comparer like `ContractRules.SameLines`, as a line's dimensions are a list).
