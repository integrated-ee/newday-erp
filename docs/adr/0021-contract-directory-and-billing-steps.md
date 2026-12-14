# ADR 0021 — Recurring contracts: a company directory of contracts and billing through follow-up steps

**Status:** proposed (contracts stream, 1 Dec 2026). **Issue:** #77. **Spec:** `docs/specs/slice-4/contracts.md`.

## Context

1. `contract.run-billing` without a contract code bills every contract of the company. A handler reads state only
   through `IReadContext.Get`/`Use` by stream id; it cannot list a record category, and versioned records publish no
   events (ADR 0006 item 4), so no synchronous projection can index them.
2. Project billing (#291, ADR 0017) already runs `sales.post-invoice` as follow-up steps of the billing command's plan.

## Decision

1. **Directory.** `contract.create` saves the contract record and, from the same handler, emits `contract.created`
   {code, customerId} into the company's stream `contracts.directory/{company}` (ADR 0006 item 4: "a module that needs
   to react to a record change emits an event from the same handler into a stream of its own"). A run for all
   contracts reads that stream, then each contract's record and billing ledger. A contract created while a run is
   deciding reruns the run (read set), so no contract is missed. Spec C1 says create emits no event; this is the one
   deviation (open question 13).
2. **Billing steps.** As in projects: the run (or `contract.bill-period`) emits one `contract.billing-requested` per
   period into `contracts.request/{company}:{salesCommandId}`, with the invoice lines priced by the contract; a sync
   reactor turns each into the `sales.post-invoice` step right after it (ids derived from the billing command id,
   contract and period, so a retry returns the same steps, ADR 0017); the module's contributor to `sales.post-invoice`
   records `contract.period-invoiced` with the drawn number and the posted net. A synchronous projection
   `contracts.invoice/{company}:{invoiceNo}` links an invoice to its period, so the contributor to
   `sales.post-credit-memo` records `contract.period-credited`. The contributor refuses a second uncredited invoice of
   one period (never billed twice, also inside one plan).
3. **Runs serialize per billing date.** `contract.billing-run-completed` goes to `contracts.run/{company}:{date}`, so
   two runs of one date conflict and the later reruns on the new state (C35).

## Consequences

- The directory stream is a write hot-spot: every contract create in a company appends to it (concurrent creates
  rerun one another), and it keeps ended contracts, so a run reads them too. An index of active contracts by next due
  date is follow-up #742 (split out of #304).
- No kernel change and no migration. A daily run reads every contract of the company and its ledger; fine for
  thousands of contracts, an index of next due dates is a follow-up if needed.
- Tests: `tests/NewDay.Modules.Contracts.Tests` (C1–C40).
