# Contracts (`src/NewDay.Modules.Contracts`)

> Recurring customer contracts and their invoicing. A contract holds lines and a billing interval; a billing run
> (usually on a schedule) posts one sales invoice per due billing period through the existing `sales.post-invoice`.
> The module does not price, tax, number or post anything itself: the sales engine does that in follow-up steps of the
> same plan. People use it through the web forms, agents through MCP, and the scheduler runs `contract.run-billing`.
> Depends on Finance (company, currencies, posting groups, tax categories, dimensions, period calendar) and Sales
> (customers, `PostSalesInvoice`, `PostSalesCreditMemo`). Country-neutral; Sales and Finance do not know it.

**Specs:** [slice-4/contracts.md](../../specs/slice-4/contracts.md) (scenarios C1–C49).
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
- **Billing run** — `contract.run-billing` for one billing date: bills every due, never-invoiced period, at most 50.

## Streams and state

All keys start with the company id (`{company}:…`).

| Stream / record | Kind | State | Fed by |
|---|---|---|---|
| `contracts.contract/{company}:{code}` | versioned record | `ContractState` (version = record version) | `contract.create`, `contract.update`, `contract.index-prices` |
| `contracts.directory/{company}` | event stream | `ContractDirectoryState` (codes in creation order) | `contract.created` |
| `contracts.billing/{company}:{code}` | event stream | `ContractBillingState` (list of `ContractBilledPeriod`; a re-billed period appears twice) | `contract.period-invoiced`, `contract.period-credited` |
| `contracts.run/{company}:{yyyy-MM-dd}` | event stream | `ContractBillingRunsState` (runs of that billing date that billed something) | `contract.billing-run-completed` |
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
| `contract.update` | Changes description, lines, end date, reference, bill-from. A member left out keeps its value; `Optional` null clears end date, reference, bill-from. No change → nothing saved. | `contract.not-found`, `contract.version-conflict` (`expectedVersion`), `contract.description-required`, line errors, end-date errors, `contract.end-date-billed` (an uncredited invoiced period ends after the new end date; suggests `sales.post-credit-memo`), bill-from errors (checked only when bill-from is given, open question 15) | new record version |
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
| `contract.run-billing` | For one contract (`contractCode`) or every contract in the directory: collects each period due on or before `billingDate`, starting at bill-from, that was **never** invoiced (credited periods are skipped, open question 9). Orders by due date, code (ordinal), period start; takes at most `ContractsModule.MaxPeriodsPerRun` = 50. Emits one `contract.billing-requested` per period and `contract.billing-run-completed` {invoiced, remaining}. Nothing due → accepted, no events. | `contract.not-found` (`contractCode`) |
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
| `contract.billing-run-completed` | run fold only; no other consumer |

## Read side

- **Record `contract`** (`/records/contract/{code}`, `ContractView`): the contract with customer name, interval and
  timing in kebab case, lines, indexations and the billing ledger (`Periods`, linking invoice and credit memo). History
  on. Record actions: `contract.update` (pre-filled code, description, expected version), `contract.index-prices`,
  `contract.bill-period` (billing date = today).
- **Query `contract.list`** (`ContractListRow`): all contract records of the company (cap 5000 rows), filter
  `customerId`, `interval`, `startDate` range; search code, description, customer name; default order code (ordinal).
  Customer names read from the sales customer records.
- **Lookup `contract`**: code + description, ordered by code.
- **Views:** grid `contract.list` (section "Projects and services", nav order 40) and form `contract.create`.

## Extension points

- **Fills:** `IScheduledInput` `ContractBillingInput` (registered in `NewDay.Server/ServerApp.cs`) — for a
  `contract.run-billing` step it sets `BillingDate` to the occurrence's date in the schedule's time zone, always
  overriding the stored argument (open question 12), and keeps the contract code. The module declares
  `ScheduledInput<RunContractBilling>(BillingDate)`.
- **Fills:** contributors to `sales.post-invoice` and `sales.post-credit-memo` (above); validators on
  `schedule.create` and `schedule.update` (`OneBillingRunPerSchedule`: refuses a second `contract.run-billing` step,
  `contract.run-billing-once-per-schedule` on `steps[i].command`, because one run can take 52 steps and a plan is capped (250 steps, ADR 0032),
  spec C45).
- **Declares:** none. A localization cannot change contract billing.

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

## Person texts (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md). Contract billing never sets `personText` on the invoice lines it posts (proved by the contract property
tests, IL19e).

## Known limits and follow-ups

- No link to Projects billing yet (spec "Issues": #77, #291).
- One run invoices at most 50 periods; the rest wait for the next run (`remaining` in `contract.billing-run-completed`).
- A credited period is never re-billed by a run, only by a person with `contract.bill-period` (open question 9).
- The `contract.create` form view does not show `billFrom`; it is settable through the command (MCP/REST).
