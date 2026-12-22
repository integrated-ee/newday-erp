# Payment reminders (#110)

**Goal.** A company with overdue sales invoices sends each customer a correct payment reminder without anyone typing
a figure and without an AI provider. New Day works out from the books which customers to remind today, at which level
and with which invoices; a person checks the list and sends it in one action. Each reminder is a numbered document
rendered from a template (wording per level, language and customer) and e-mailed to the customer, or printed. When the
company claims them, late interest and the fixed compensation for recovery costs are shown, computed by rules the
localization supplies (Estonia: Võlaõigusseadus § 113 and § 113¹). An agent, once one exists, only proposes, through
the same command.

**Status.** Draft for the orchestrator, 22 Dec 2026, from issue #110 ("Propose and send reminders for overdue
invoices. Reminder levels; tone per customer; uses document pipeline and email"). Not yet reviewed by `code-reviewer`;
not approved.

**Issues.** #110. It uses what #93 and #345 built (SMTP sending, bounces, the daily limit). Increments A to J
(section 13) need no language model and no mailbox. The agent (K) waits for #103, #104 and #106, and customer replies
(L) wait for #105, #113 and #349; both are outlined in section 14. Decision rules follow ADR 0041 (#549).

Notation as in `docs/specs/slice-1.md`: **Given** state or commands · **When** a command or a read · **Then** records,
events or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns the same
events, errors and warnings and writes nothing (design rule 3). Commands marked `[RequiresReason]` carry a reason unless
the scenario says otherwise.

## What exists today

| Area | What is there | Where |
| --- | --- | --- |
| Open items | Every posted sales invoice opens a receivable item (`payments.open-item/{company}:{documentNo}`, kind `sales-invoice`, party, due date, currency, amount, payment reference). Payments and credit memos settle it (`OpenItemSettled` with a posting date), `settlement.unapply` gives the amount back (`ItemSettlement.UnappliedOn`), `settlement.write-off` closes it. `OpenItemState.Remaining` is what is still owed. List index `payments.open-item-list`, query `open-item.list`. | `src/NewDay.Modules.Payments/PaymentEvents.cs` (`OpenItemOpened`, `OpenItemSettled`, `ItemSettlement`, `OpenItemState`, `OpenItemKinds`), `PaymentCommands.cs`, `OpenAmounts.cs` |
| Aging | The aged receivables report buckets items by days overdue; the home key figures count overdue items. Reads only. | `src/NewDay.Modules.Reporting/Aged.cs` (`AgedRequest`, `AgedItem.DaysOverdue`), `KeyFigures.cs` (`Overdue`, `OverdueCount`) |
| Customers | E-mail, language, blocked, registration and VAT numbers, natural person. | `src/NewDay.Modules.Sales/Customers.cs` (`CustomerState`) |
| Sales assistant | Drops selling signals for customers with invoices 15 or more days overdue ("Collecting is #110's job"). | `src/NewDay.Modules.SalesAssistant/Gathering.cs` |
| Document output | Two document types, hard-coded: `sales-invoice` and `sales-credit-memo` (`DocumentTypes.All`). Templates are versioned records checked against the type's data contract (`template.unknown-field`). Selection order: the customer's pinned template (`documents.set-template-for-party`), the company's, then system templates (country, then neutral). The render worker renders after `sales.invoice-posted`, `sales.credit-memo-posted` or `documents.render-requested`, from the issue snapshot (`documents.document-issued`), to PDF/A through Gotenberg. | `src/NewDay.Modules.Documents/Templates.cs`, `DocumentModel.cs`, `DocumentRenderWorker.cs` (type check at line 154, models built from sales states at lines 361–380), `TemplateSelection.cs`, `AsPosted.cs`, `DocumentHandlers.cs` |
| E-mail | `email.send` (people only) mails the latest rendered PDF of a posted document to one address. The worker sends through SMTP (Mailpit locally), records bounces, flags addresses and holds messages over the daily limit of 200. Messages not sent after 30 minutes appear in the queue. Only the two sales document types are accepted. | `src/NewDay.Modules.Documents/Email/EmailContracts.cs` (`SendDocumentEmail`, `DocumentEmailRequested`, `EmailStatus`), `EmailHandlers.cs` (document types at line 297), `EmailWorker.cs` (`DocumentEmailWorker`, `EmailQueueSource`), `EmailTransport.cs` |
| Other channels | E-invoices go to an operator, for sales invoices and credit memos only. There is no postal or SMS channel. | `src/NewDay.Modules.EInvoicing` |
| Schedules | `schedule.*` commands. `ScheduleRunner` runs due occurrences as the schedule's saver. An `IScheduledInput` fills members that need I/O, or skips with `ScheduledInputResult.Nothing`. | `src/NewDay.Kernel.Abstractions/Schedules.cs`, `src/NewDay.Kernel/Scheduling/ScheduleRunner.cs` |
| Agents | `src/` has no agent runner and no language model client. External agents use the generated MCP tools with an agent token whose ceiling is a list of command patterns. | `src/NewDay.Contracts/Generation/McpToolSchema.cs`, `src/NewDay.Host/Identity/IdentityStartup.cs` (`SeededAgentCommands`) |
| Policy and approvals | Company policy rules per actor kind and command: suggest-only, approval required, auto-run with notice, auto-run silent. Approvals wait in the queue, with four-eyes. Consequence classes raise agents' changes that come from documents to approval required. When no rule matches, no policy applies. | `src/NewDay.Kernel.Abstractions/Policies.cs`, `src/NewDay.Kernel/Policies/PlanPolicy.cs` |
| Decision rules | `ProviderSlot.Chained` with a built-in rule, company bindings and refinements. `numbering.series` picks the series of a new number. | `src/NewDay.Kernel.Abstractions/Hooks.cs`, `Rules.cs`, `Numbering.cs`, `NumberSeries.cs` |
| Localization | The Estonian pack defines number series per company. Its providers answer only for their own pack (`PaymentSetupProvider` checks `PackCode`). | `src/NewDay.Localization.EE/EstonianSetup.cs` (`EstonianNumberSeries`), `EstonianLocalizationModule.cs` |
| Reminders | Nothing: no command, record, document type, template or e-mail text. | — |

The design doc already names this feature (`docs/design/documents-reporting-migration.md`, "Document output"): a
payment reminder is a document rendered when `collections.send-reminder` commits, from a series that need not be
gapless, sent by e-mail. Agents may add only a short checked note, sending starts in suggest-only mode, and customer
replies are untrusted input. This spec follows that. Three readings, none of which changes a decision: "policy decides
the reminder level" is the company's reminder terms (decision 5), not the kernel's autonomy policy; the design doc's
`agent_note` is the reminder's `note`; the architecture part lists reminders among scheduled jobs, which happens only
with automatic sending (question 1).

## Test data

Company **A**: Demo OÜ, base currency EUR, time zone Europe/Tallinn, the Estonian pack, company e-mail
`arved@demo.example`, number series `RE` (prefix `RE-`), the Collections module installed. Its settings are the
built-in defaults with `enabled` true unless a scenario says otherwise. People: **Eva** (`p-eva`), accountant, with
`setup.admin`, `collections.send` and `payment.post`; **Juhan** (`p-juhan`) with `collections.send` only. Agent **Bot**
(`a-bot`, owner Eva) with `collections.send`. No policy rules unless a scenario says so. Company **B** has no
localization.

**Statutory test provider.** Tests register a provider `test-statutory` on the statutory slot. For company A it
answers 10.00 % a year for 1 Jul–31 Dec 2026 and 9.50 % for 1 Jan–30 Jun 2027 (reference rates 2.00 % and 1.50 % plus
8 points; test values, not Eesti Pank's), and 40.00 EUR per invoice for business obligors. The real Estonian provider
is tested separately (RM44).

**Customers** (EUR, payment terms 14 days, default reminder terms):

| Code | Customer | Kind | E-mail | Language |
| --- | --- | --- | --- | --- |
| K | Kask OÜ | business (reg. no. 10000001) | `arved@kask.example` | et |
| T | Tamm AS | business (10000002) | `finance@tamm.example` | en |
| L | Lepp OÜ | business (10000003) | `raamat@lepp.example` | et |
| S | Mari Saar | consumer (no registration or VAT number) | `mari@saar.example` | et |
| U | Uus Ehitus OÜ | business (10000005) | none | et |
| P | Pärn OÜ | business (10000006) | `info@parn.example` | et |

**Invoices** (posted sales invoices, so open items of kind `sales-invoice`):

| Invoice | Customer | Date | Due | Amount | Since then |
| --- | --- | --- | --- | --- | --- |
| SI-101 | K | 17 Oct 2026 | 31 Oct 2026 | 1,200.00 | payment PR-7 500.00 applied, posted 20 Nov 2026: 700.00 open |
| SI-102 | K | 16 Nov 2026 | 30 Nov 2026 | 300.00 | |
| SI-103 | K | 6 Dec 2026 | 20 Dec 2026 | 450.00 | |
| SI-110 | T | 22 Nov 2026 | 6 Dec 2026 | 2,000.00 | |
| SI-111 | T | 17 Nov 2026 | 1 Dec 2026 | 800.00 | held by Eva on 8 Dec, reason `disputed`, reason text "Customer reports damaged goods" |
| SI-120 | L | 1 Oct 2026 | 15 Oct 2026 | 5,000.00 | Eva stopped reminders for L on 2 Dec, reason `payment-plan` |
| SI-130 | S | 18 Oct 2026 | 1 Nov 2026 | 89.00 | |
| SI-140 | U | 11 Nov 2026 | 25 Nov 2026 | 640.00 | |
| SI-150 | P | 6 Nov 2026 | 20 Nov 2026 | 600.00 | P's payment PR-9 450.00 received 10 Dec 2026, not applied |

**Reminders sent before:** RE-1 on 9 Nov 2026 to K (SI-101 raised to level 1), RE-2 on 23 Nov to K (SI-101 raised to
level 2), RE-3 on 9 Nov to S (SI-130 raised to level 1). The reminder date is **14 Dec 2026** (a Monday) unless a
scenario says otherwise. Days are calendar days.

## Decisions

1. **A new module.** `NewDay.Modules.Collections` (module `collections`; contracts `collections.*`, as the design doc
   names `collections.send-reminder`). It depends on Kernel, Finance (currencies), Sales (customers) and Payments (open
   items). Documents depends on it, as Documents already depends on Sales, so that it can render and e-mail reminders;
   Collections never references Documents. The module is country-neutral and is added to
   `CountryNeutralityTests.CoreAssemblies`.
2. **What is reminded.** Open items of kind `sales-invoice` whose party is a customer, with an open amount above zero
   and due before the reminder date. The customer's open credits in the same currency (received payments not fully
   applied, credit memos not applied) are listed as credits and reduce the amount asked for. Paid, reversed and
   written-off invoices are closed and never reminded. Blocked customers are reminded like any other.
3. **One reminder per customer and currency.** It lists every overdue invoice of that customer in that currency that is
   not held, oldest due date first. Each line has a level: either raised by this reminder (the invoice's level plus
   one) or listed at the level it already has (0 = never reminded). The reminder's level is its highest raised level.
   The terms' last level is the **final reminder**.
4. **Levels go up one step at a time.** An invoice's level is the highest level among the reminders that raised it and
   were not cancelled. No command skips a level, so no customer gets a final reminder first.
5. **Terms, and tone per customer.** The company keeps named reminder terms in its settings. Each level has: the days
   overdue it needs, the days since the invoice's previous reminder it needs (0 for level 1), the days the customer has
   to pay (the letter's pay-by date) and whether charges are shown. The built-in terms `STANDARD`:
   - level 1 at 7 days overdue;
   - level 2 at 21 days overdue and 14 days after the previous reminder;
   - level 3 (final) at 35 days overdue and 14 days after the previous reminder;
   - 7 days to pay at every level, and charges from level 2.

   A customer may have other terms (`collections.set-customer-terms`). Together with a template pinned for the customer
   (`documents.set-template-for-party`, which exists), this is the issue's "tone per customer", without a model.
6. **Proposals are computed when read and never stored.** The built-in rule (section 3) runs over the books in
   `collections.proposals`, on the page and for the queue item, for today or a later day. Nothing is written until
   someone sends, so release 1 needs no schedule.
7. **Sending is one command per reminder, with explicit lines.** `collections.send-reminder` names the customer, the
   currency, the invoices with their levels and the channel. It recomputes every figure from the books, draws the
   number and stores the reminder. Anything that protects the customer is a refusal: a held invoice, a stopped
   customer, a skipped level, a closed or not yet overdue invoice, or credits that cover the amount. What only the
   terms say is a warning (`collections.earlier-than-terms`, `collections.reminded-recently`). So a person may remind
   earlier, with the warning in view, and an outside app or agent gets the same checks as a person.
8. **Delivery.** Channel `email` sends to the customer's e-mail address on record at that moment. With `manual`, New Day
   only renders the PDF, and the person prints or sends it. The address is not a command member, so no agent, outside
   app or text can redirect a claim to another address (design rule 7). To send to another address, a person uses the
   existing `email.send` on the rendered reminder.
9. **Late interest** (the built-in rule) is simple interest per invoice. It accrues for each day from the day after the
   due date through the reminder date, on the amount open at the start of that day, at the annual rate in force that
   day, as days / 365. The total is rounded once per invoice to the currency's decimals, half away from zero.
   - A payment counts from the day after its posting date.
   - A credit memo applied to the invoice reduces it from the start, because the credited part was never owed.
   - A settlement that was later unapplied counts as never made.
   - Interest is never charged on interest or fees (no compounding; VÕS § 113 (6)).
10. **Charges are a claim, not a posting.** When the company turns them on, interest and fees appear on reminders whose
    level shows charges; nothing is booked. When the customer pays them, the money is recorded with the existing
    commands (question 2). Once an invoice is paid it leaves the reminders, and its interest and fee are not pursued.
    The compensation is one claim per invoice: every reminder that lists the invoice shows the same fee again, so fees
    never add up across reminders.
11. **The law comes from the localization.** The slot `collections.statutory-late-charges` is a statutory slot, not a
    decision rule (ADR 0041 decision 4), and the core's answer is nothing. `Localization.EE` answers for companies with
    the Estonian pack:
    - the late-interest rate of VÕS § 113 (1): the § 94 rate of the half-year plus 8 points, from a table in the
      module copied from Eesti Pank's notices;
    - the 40 € compensation of § 113¹, for business obligors only (§ 113¹ (4)).

    If the table lacks a half-year the reminder needs, that reminder gets no statutory interest at all, with the
    warning `collections.statutory-rate-missing`; the rate is never guessed. A company may claim its contract rate
    instead (`contract-rate`; § 113 (1) gives precedence to a higher agreed rate).
12. **Holds and stops** are versioned records with a reason code and an optional end date. The free-text reason stays
    in the command's provenance and audit, never in a record a rule reads. A hold has consequence class
    `payment-terms`, so a hold an agent proposes from a document (an e-mail, later) waits for approval.
13. **Cancelling** a sent reminder is a person's correction. The reminder is marked cancelled, and its invoices' levels
    and the customer's last reminder date return to what they would be without it. The e-mail and the PDF stay: nothing
    is unsent. A cancellation is final; to remind again, send a new reminder.
14. **Agents start at suggest-only**, as the design doc says. `collections.send-reminder` declares that level as its
    default for agents and plugins (a kernel attribute, section 7). Only a policy rule that names the command can lift
    it. The only free text anyone (agent or person) may add is the `note`, which a validator checks (section 5).
15. **Numbers** come from series `RE`, through a new site `collections.reminder` of the numbering rule. The design doc
    allows a series with gaps, but the kernel draws without gaps anyway. The Estonian pack adds `RE` in its next
    version. A company without the series gets `kernel.unknown-number-series`.
16. **Off until turned on** (`enabled`, default false), as for the sales assistant (its decision 17). While off,
    proposals still preview but sending is refused.
17. **The reminder date is the kernel's UTC date** (`[ServerFilled, ClockDate] On`), the limit the sales assistant
    accepted (its decision 19).
18. **A minimum amount and a gap.** There is no proposal when the amount asked for (open amounts minus credits) is
    below `minimumAmount` (default 5.00, in the reminder's currency), or when the customer had a reminder in that
    currency fewer than `customerMinDays` (default 7) days ago.

## How the design rules apply

- **Commands, not table writes.** Every change is one of the eight commands below. Documents and e-mail react through
  hooks on those commands and through their own internal commands.
- **Deterministic core.** Handlers and rules are pure. The date is server-filled, and the proposals for a day are a
  function of the books and the settings. Rates come from a table in code, not from a fetch. No language model takes
  part in selection, figures or numbering.
- **Simulate.** Every command simulates on the commit path (RM45). The proposals read and the draft preview (RM80)
  compute without writing, and an agent's suggestion is a simulated plan (RM70).
- **Reversals.** What can be undone, and how:

  | What | How it is undone |
  | --- | --- |
  | A sent reminder (the record) | `collections.cancel-reminder`; levels and dates are restored. The cancellation itself is final. |
  | The e-mail or printed letter | Cannot be undone. A person tells the customer if needed. |
  | The PDF | Never changes. `documents.request-render` makes a new version from the same snapshot. |
  | Holds, stops, customer terms | `collections.release-invoice`, `collections.resume-reminders`, set again. |
  | Settings | Set again; versions keep the history. |
  | Interest and fees | Not booked, so there is nothing to reverse. |
  | Ledger | Never touched. |
- **One contract.** Commands, events, rule requests and results are sealed records with contract names. REST, MCP
  tools, UI metadata, the reference docs and the template data contract come from them. The proposals endpoint is a
  declared contract with a generated MCP read tool.
- **Untrusted input stays out (rule 7).**
  - Nothing in this module reads text from e-mails, PDFs or e-invoices. The selection reads open items, holds, terms
    and histories, all structured.
  - Reason texts stay in provenance; records hold codes.
  - The `note` is the only free text that reaches a customer. It is validated, HTML-encoded by the template engine like
    every value, and never read by a rule.
  - The recipient comes from the customer record, never from the command.
  - Customer replies are not read in this spec. Increment L adds them through structured extraction, and any hold
    proposed from a reply waits for approval (decision 12).
- **Country-neutral core.** The module names no country, law or authority. The rates, the fee, the Estonian wording and
  the law citations live in `Localization.EE`.
- **Personal data.**
  - The reminder event's `recipient` and `note` are `[PersonalData("customer", nameof(CustomerId))]` with the master
    key: erased with the customer, since a reminder is not a document accounting law requires to be kept. The e-mail
    module's own copy of the address is not sealed yet (#349).
  - The customer's name and address on the letter come from Documents' issue snapshot (`documents.document-issued`),
    sealed as an invoice's snapshot is. The rendered PDF holds them in the stored file, as an invoice PDF does; sealing
    and deleting stored renders is personal-data increment 2.
  - Nothing logs an address.

## Model

### Records and streams

| Name | Kind | Key | State |
| --- | --- | --- | --- |
| Settings | versioned record | `collections.settings/{company:D}` | `ReminderSettings` (below) |
| Customer | versioned record | `collections.customer/{company:D}:{customer:D}` | `CustomerReminderState(string? TermsCode, ReminderStop? Stop)`, `ReminderStop(StopReason Reason, DateOnly StoppedOn, DateOnly? Until)` |
| Hold | versioned record | `collections.hold/{company:D}:{documentNo}` | `InvoiceHoldState(InvoiceHold? Hold)`, `InvoiceHold(HoldReason Reason, DateOnly HeldOn, DateOnly? Until)` |
| Invoice history | versioned record (bookkeeping) | `collections.invoice-history/{company:D}:{documentNo}` | `InvoiceReminderHistory(IReadOnlyList<InvoiceReminderEntry> Entries)`, `InvoiceReminderEntry(Guid ReminderId, string ReminderNo, DateOnly On, int Level, bool Raised, bool Cancelled)` |
| Customer history | versioned record (bookkeeping) | `collections.customer-history/{company:D}:{customer:D}` | `CustomerReminderHistory(IReadOnlyList<CustomerReminderEntry> Entries)`, `CustomerReminderEntry(Guid ReminderId, string Currency, DateOnly On, bool Cancelled)`; the 50 newest entries per currency are kept |
| Reminder | event-sourced | `collections.reminder/{company:D}:{reminderId:D}` | `ReminderState(ReminderSent Sent, ReminderCancelled? Cancelled)`; the reminder id is the sending command's id |

A `documentNo` in a key is escaped as in the open item's stream key. Terms used below:

- An invoice's **level** is the highest `Level` among its entries that are `Raised` and not `Cancelled`, or 0 when it
  has none.
- Its **last reminded on** is the latest `On` among those entries.
- A customer's **last reminder** in a currency is the latest `On` of its entries in that currency that are not
  cancelled.
- A stop or hold is **active** on a day `d` when it exists and its `Until` is null or `d ≤ Until`.

Only the module's commands write these records. `record.restore-version` on any of them is refused
`collections.restore-not-allowed` (field `record`). Going back is done with the commands themselves: set the settings
or terms again, resume, release.

### Settings and terms

`ReminderSettings(bool Enabled, string DefaultTerms, IReadOnlyList<ReminderTerms> Terms, decimal MinimumAmount, int
CustomerMinDays, LateChargeSettings Charges)`, `ReminderTerms(string Code, string Name, IReadOnlyList<ReminderLevel>
Levels)`, `ReminderLevel(int DaysOverdue, int DaysAfterPrevious, int PayWithinDays, bool Charges)` (level n is the n-th
entry), `LateChargeSettings(InterestMode Interest, decimal? ContractRatePercent, bool Compensation)`, `InterestMode {
None, Statutory, ContractRate }`.

**Built-in defaults** (`ReminderDefaults.Settings`), used while no record exists:
- `Enabled` false, `DefaultTerms` `STANDARD`;
- one terms, `STANDARD` "Standard", with levels (7, 0, 7, false), (21, 14, 7, true) and (35, 14, 7, true);
- `MinimumAmount` 5.00, `CustomerMinDays` 7;
- charges `None`, no contract rate, no compensation.

**Validation.** A broken rule is refused `collections.settings-invalid`, with the field path:
- 1 to 10 terms. Each code is 1–20 characters of `A-Z 0-9 -` and unique; each name is 1–100 characters without line
  breaks.
- 1 to 5 levels per terms. `DaysOverdue` is 0–365 and greater than the previous level's. `DaysAfterPrevious` is 0 for
  level 1 and 1–365 for the others. `PayWithinDays` is 1–60.
- `DefaultTerms` names one of the terms.
- `MinimumAmount` is 0 to 1,000,000.00, with at most 2 decimals. `CustomerMinDays` is 0–90.
- `ContractRatePercent` is given exactly when `Interest` is `ContractRate`: above 0, at most 100, at most 4 decimals.
- `Statutory` interest, or `Compensation` true, needs the statutory slot to answer for the company (asked for the
  command's date). Otherwise the refusal is `collections.statutory-not-available` (field `settings.charges.interest` or
  `settings.charges.compensation`).

### The rules (ADR 0041)

| Slot | Kind | Request → result | Built-in | Check (on results that did not come from the built-in) | Replaced from outside by |
| --- | --- | --- | --- | --- | --- |
| `collections.reminder-selection` | decision rule (company-bindable) | `ReminderSelectionRequest` → `ReminderSelectionResult` | section 3 | Each proposal: a customer of the request that is not stopped, in one of its currencies, at most once. Its lines: that customer's invoices of the request in that currency, not held, each once, at the invoice's level or one more and at most the terms' last level. At least one line raised; the proposal's level is its highest raised level. Otherwise `kernel.rule-result-invalid` | `collections.send-reminder` with explicit lines, `source` and `externalRef`: an outside system that picks reminders itself submits the ordinary command |
| `collections.late-charges` | decision rule (company-bindable) | `LateChargesRequest` → `LateChargesResult` | decisions 9–11, section 4 | Lines only for invoices of the request; at most one interest charge and one fee each. Amounts 0 or more, at the currency's decimals. Periods inside the days after the due date through the reminder date; principal at most the invoice amount. Fees only when `compensation` is on. Nothing at all when the request says the level shows no charges | Not by command. A claim's figures come only from the books and the company's bound rule (design doc: amounts come only from the contract) |
| `collections.statutory-late-charges` | statutory slot (not bindable) | `StatutoryLateChargesRequest` → `StatutoryLateCharges?` | null: the core knows no law | — | — (a localization answers; ADR 0041 decision 4) |
| `numbering.series` (exists) | decision rule | new site `collections.reminder`, default series `RE` | the default series | as today | — |

**Selection.**
- `ReminderSelectionRequest(CompanyId Company, DateOnly AsOf, ReminderSettings Settings, IReadOnlyList<CustomerFacts>
  Customers) : IRuleRequest`, contract `collections.selection-request`.
  - `CustomerFacts(Guid CustomerId, ReminderTerms Terms, bool TermsMissing, bool Stopped, bool HasEmail,
    IReadOnlyList<LastReminder> LastReminders, IReadOnlyList<InvoiceFacts> Invoices, IReadOnlyList<CreditFacts>
    Credits)`: the customers with an open sales invoice due before `AsOf`. `Terms` are the customer's own, or the
    default terms with `TermsMissing` when the customer's code is no longer in the settings.
  - `InvoiceFacts(string DocumentNo, string Currency, DateOnly DueDate, decimal Remaining, bool Held, int Level,
    DateOnly? LastRemindedOn)`.
  - `CreditFacts(string DocumentNo, string Kind, string Currency, decimal Remaining)`, with the remaining amount
    positive.
  - `LastReminder(string Currency, DateOnly On)`.
- `ReminderSelectionResult(IReadOnlyList<ReminderProposal> Proposals, IReadOnlyList<NotProposed> NotProposed)`,
  contract `collections.selection-result`.
  - `ReminderProposal(Guid CustomerId, string Currency, int Level, IReadOnlyList<ProposedLine> Lines, ReminderChannel
    Channel)`, with `ProposedLine(string DocumentNo, int Level, bool Raised)`.
  - `NotProposed(Guid CustomerId, string Currency, NotProposedReason Reason, DateOnly? NextOn)`, with
    `NotProposedReason { Stopped, AllHeld, FinalLevelReached, NotYetDue, RemindedRecently, CreditsCover, BelowMinimum
    }`.

**Late charges.**
- `LateChargesRequest(CompanyId Company, DateOnly AsOf, string Currency, int CurrencyDecimals, bool ShowCharges, bool
  BusinessObligor, LateChargeSettings Settings, StatutoryLateCharges? Statutory, IReadOnlyList<ChargeInvoice>
  Invoices) : IRuleRequest`, contract `collections.late-charges-request`.
  - `ChargeInvoice(string DocumentNo, DateOnly DueDate, decimal Amount, IReadOnlyList<SettlementFact> Settlements)`.
  - `SettlementFact(DateOnly PostingDate, decimal Amount, bool CreditMemo)`: settlements not unapplied, with positive
    amounts.
- `LateChargesResult(IReadOnlyList<InterestCharge> Interest, IReadOnlyList<FeeCharge> Fees, IReadOnlyList<string>
  Problems)`, contract `collections.late-charges-result`.
  - `InterestCharge(string DocumentNo, IReadOnlyList<InterestPeriod> Periods, decimal Amount)`, with
    `InterestPeriod(DateOnly From, DateOnly To, decimal Principal, decimal AnnualPercent, int Days)`. `From` and `To`
    are the first and last day counted.
  - `FeeCharge(string DocumentNo, decimal Amount)`.
  - `Problems` holds codes, such as `statutory-rate-missing`.

**Statutory.**
- `StatutoryLateChargesRequest(CompanyId Company, string? Country, bool BusinessObligor, DateOnly From, DateOnly To)`,
  contract `collections.statutory-request`. `Country` is the country of the company's pack. A customer with a
  registration or VAT number is a business obligor.
- `StatutoryLateCharges(IReadOnlyList<StatutoryRate> Rates, decimal? FeePerInvoice, string? FeeCurrency)`, with
  `StatutoryRate(DateOnly From, DateOnly To, decimal AnnualPercent)`: the periods it knows inside the span, dates
  inclusive.

### Commands

| Contract | Record | Who | Scope |
| --- | --- | --- | --- |
| `collections.set-settings` | `SetReminderSettings(CommandId, ReminderSettings Settings)`, `[RequiresReason]`, `IPersonCommitRule` | a person | `setup.admin` |
| `collections.set-customer-terms` | `SetCustomerReminderTerms(CommandId, Guid CustomerId, string? TermsCode)`; null = the default terms | anyone | `collections.send` |
| `collections.stop-reminders` | `StopReminders(CommandId, Guid CustomerId, StopReason Reason, DateOnly? Until = null, [ServerFilled, ClockDate] DateOnly? On = null)`, `[RequiresReason]` | anyone | `collections.send` |
| `collections.resume-reminders` | `ResumeReminders(CommandId, Guid CustomerId)` | anyone | `collections.send` |
| `collections.hold-invoice` | `HoldInvoice(CommandId, string DocumentNo, HoldReason Reason, DateOnly? Until = null, [ServerFilled, ClockDate] DateOnly? On = null)`, `[RequiresReason]`, `[ConsequenceClass(PaymentTerms)]` | anyone | `collections.send` |
| `collections.release-invoice` | `ReleaseInvoice(CommandId, string DocumentNo)` | anyone | `collections.send` |
| `collections.send-reminder` | `SendReminder(CommandId, Guid CustomerId, string Currency, IReadOnlyList<ReminderLineInput> Lines, ReminderChannel Channel, string? Note = null, string? Source = null, string? ExternalRef = null, [ServerFilled, ClockDate] DateOnly? On = null)` with `ReminderLineInput(string DocumentNo, int Level)`; `[DefaultAutonomy(AutonomyLevel.SuggestOnly)]` | anyone; agents and plugins (outside apps sign in as service principals, which act as plugins) suggest-only unless a rule naming the command says otherwise | `collections.send` |
| `collections.cancel-reminder` | `CancelReminder(CommandId, Guid ReminderId, CancelReason Reason, [ServerFilled, ClockDate] DateOnly? On = null)`, `[RequiresReason]`, `IPersonCommitRule` | a person | `collections.send` |

The enums (contract names in kebab case):
- `ReminderChannel { Email, Manual }`;
- `StopReason { PaymentPlan, CollectionAgency, Insolvency, HandledPersonally, Other }`;
- `HoldReason { Disputed, PaymentPromised, Other }`;
- `CancelReason { SentInError, PaidBefore, Disputed, Other }`.

What each command does beyond its record:
- **Stop and hold.** Stopping a stopped customer, or holding a held invoice, replaces the stop or hold; the same
  values again change nothing. `Until` must be after `On` and at most 366 days after it (`collections.until-invalid`,
  rules `future` and `within-a-year`).
- **Holding needs an open sales invoice**, overdue or not, since a dispute can start before the due date.
- **Release and resume need an active hold or stop** (`collections.not-held`, `collections.not-stopped`).
- **`collections.send-reminder`** checks what section 5 lists. `Source` is 1–64 characters of `a-z 0-9 . -`
  (`collections.source-invalid`); `ExternalRef` is 1–200 characters of `A-Z a-z 0-9 . _ : -`
  (`collections.external-ref-invalid`). Both are display-only (ADR 0041 decision 6).
- **Agents and schedules.** There is no scheduled input for `collections.send-reminder`, so a schedule cannot pick the
  day's reminders (question 1).

### Events

**`collections.reminder-sent`** (`ReminderSent`): `ReminderId, No, CustomerId, Currency, CurrencyDecimals, Level,
LevelCount, TermsCode, Date, PayBy, Channel, Recipient?, Lines, Credits, Charges, Totals, Note?, Source?, ExternalRef?`.
Its parts:
- `ReminderLine(string DocumentNo, DateOnly DocumentDate, DateOnly DueDate, int DaysOverdue, decimal Amount, decimal
  Settled, decimal Remaining, string? PaymentReference, int Level, bool Raised)`;
- `ReminderCredit(string DocumentNo, string Kind, decimal Amount)`;
- `ReminderCharges(InterestMode Basis, IReadOnlyList<InterestCharge> Interest, IReadOnlyList<FeeCharge> Fees)`;
- `ReminderTotals(decimal Remaining, decimal Credits, decimal Interest, decimal Fees, decimal TotalDue)`, where
  `TotalDue = Remaining − Credits + Interest + Fees`.

`Recipient` is the customer's e-mail when the channel is e-mail. `Recipient` and `Note` are personal data of the
customer (see "Personal data" above), and the note is `[AgentVisible(TrustReasons.CompanyText)]`. `PayBy` is `Date`
plus the level's `PayWithinDays`.

**`collections.reminder-cancelled`**: `ReminderCancelled(Guid ReminderId, DateOnly On, CancelReason Reason)`.

Holds, stops, terms and settings are versioned records: their history is their versions, with provenance.

### Reads

- **`collections.proposals`** is a module endpoint (one contract, with a generated MCP read tool).
  - Request: `ReminderProposalsRequest(DateOnly? AsOf, Guid? CustomerId, ReminderSettings? Settings)`. `asOf` defaults
    to the read's today (the kernel's UTC date) and may be up to 90 days later. A past date, or one more than 90 days
    ahead, is refused `collections.as-of-invalid`. A later day gives a forecast; the page offers Send only for today.
  - Each proposal carries the `SendReminder` input that would send it, the figures the command would store (lines,
    credits, charges, totals, pay-by date, level count), the customer's name and its warnings.
  - Each not-proposed row carries its reason and `NextOn`; for `Stopped`, also the stop's reason and end.
  - Proposals are ordered by level descending, then total due descending, then customer id. The read writes nothing.
  - With unsaved `settings`, it shows what those settings would propose (the settings form's preview).
  - Over more than 2,000 overdue invoices, it answers `collections.too-many-invoices`; with `customerId` it is always
    within reach.
- **`collections.reminders`** is a query over list index `collections.reminder-list`. Columns: number, date, customer,
  currency, level, final, total due, channel, status (`sent`, `cancelled`). Filters: `customerId`, `status`, `from`,
  `to`. Newest first.
- **Record view `collections.reminder`**: the reminder with its lines, credits, charges, totals and cancellation, the
  PDF's status (`GET /documents/payment-reminder/{no}`) and its e-mail messages (`email.list` for the document).
- **`collections.invoice-reminders`** (query, filter `documentNo`): the invoice's hold and reminder history. It is the
  related list "Reminders" on the sales invoice record, with the actions "Hold from reminders" and "Include in
  reminders again".
- **Customer record**: the related list "Payment reminders" (`collections.reminders` with `customerId`), and the
  customer's terms and stop with the actions "Set reminder terms", "Stop reminders" and "Resume reminders"
  (`docs/specs/ui-extensions.md`).
- **Queue**: `CollectionsQueueSource` (an `IQueueSource`). While reminders are on, it shows one item per company,
  "Payment reminders to send: N", when today's proposals are not empty. The item links to the page.
- **Access**: everything above needs `collections.send`; the record view is also readable with `documents.read`.

### Errors and warnings

| Code | Field | When | Suggests |
| --- | --- | --- | --- |
| `collections.disabled` | — | sending while `enabled` is false | `collections.set-settings` |
| `collections.settings-invalid` | `settings.…` | a settings rule above | — |
| `collections.statutory-not-available` | `settings.charges.interest` / `settings.charges.compensation` | the statutory slot does not answer for the company | `collections.set-settings` with `contract-rate` |
| `collections.person-only` | — | an agent or plugin sets the settings or cancels a reminder | — |
| `collections.terms-unknown` | `termsCode` | no such terms in the settings | `collections.set-settings` |
| `collections.until-invalid` | `until` | rule `future` or `within-a-year` | — |
| `collections.not-stopped` / `collections.not-held` | `customerId` / `documentNo` | resume or release with nothing active | — |
| `collections.invoice-not-found` | `documentNo`, `lines[i].documentNo` | no open item of kind `sales-invoice` with that number | `open-item.list` |
| `collections.invoice-closed` | same | nothing is open on the invoice | — |
| `collections.invoice-not-of-customer` | `lines[i].documentNo` | another customer (rule `customer`) or currency (rule `currency`) | — |
| `collections.invoice-not-overdue` | `lines[i].documentNo` | due on or after the reminder date | — |
| `collections.invoice-held` | `lines[i].documentNo` | a hold is active | `collections.release-invoice` |
| `collections.customer-stopped` | `customerId` | a stop is active | `collections.resume-reminders` |
| `collections.level-invalid` | `lines[i].level` | rule `beyond-final` (above the terms' last level), otherwise `next-or-current` (neither the invoice's level nor one more; argument `level`) | — |
| `collections.nothing-raised` | `lines` | no line raises a level | — |
| `collections.lines-invalid` | `lines`, `lines[i].documentNo` | rule `empty`, `too-many` (over 200) or `duplicate` | — |
| `collections.credits-cover` | `lines` | the customer's open credits in the currency are at least the open amounts | `settlement.apply-payment` |
| `collections.customer-email-missing` | `channel` | channel `email`, and the customer has no e-mail | `customer.update` |
| `email.address-suppressed` (Documents' validator) | `channel` | the customer's address is flagged | `email.clear-address-flag` |
| `collections.note-invalid` | `note` | rule `length`, `url`, `email`, `iban`, `amount` or `number` (section 5) | — |
| `collections.source-invalid` / `collections.external-ref-invalid` | `source` / `externalRef` | the shape above | — |
| `kernel.unknown-number-series` | — | the company has no series `RE` | `number-series.define` |
| `collections.reminder-not-found` / `collections.reminder-already-cancelled` | `reminderId` | — | — |
| `collections.restore-not-allowed` | `record` | `record.restore-version` on a collections record | — |
| `collections.as-of-invalid` | `asOf` | proposals for a past day or more than 90 days ahead | — |
| `collections.too-many-invoices` | — | proposals over more than 2,000 overdue invoices | — |
| `kernel.rule-result-invalid` | — | a bound rule's result fails its slot's check | `rule-binding.set` |

**Warnings** (the command is accepted with them; warnings carry no suggestion):
- `collections.earlier-than-terms` (`lines[i].level`; arguments: days overdue and days since the previous reminder,
  against the terms' values);
- `collections.reminded-recently` (argument: the last reminder's date);
- `collections.below-minimum` (arguments: the amount asked for and the minimum);
- `collections.terms-missing` (`customerId`: the customer's terms are gone, so the default terms were used);
- `collections.statutory-rate-missing` (argument: the first day without a rate);
- on proposals only: `collections.no-email` (channel `manual` proposed) and `collections.unapplied-credit` (argument:
  the credit's number; its text says to apply it first).

## 1. Settings and terms

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM1 | No settings record | Read the settings / `collections.proposals` | The built-in defaults, `enabled` false / proposals are computed anyway, as a preview |
| RM2 | — | Eva: `collections.set-settings` with the defaults and `enabled` true, reason "Start reminders" | Version 1; the change log names Eva and the reason |
| RM3 | — | The same by Bot / by Juhan (no `setup.admin`) / without a reason | `collections.person-only` / `auth.missing-scope` / `kernel.reason-required` (`provenance.reason`); nothing saved |
| RM4 | — | Terms code `std 1` / two terms `STANDARD` / 6 levels / level 2 at 7 days overdue (level 1 is at 7) / level 1 with days after previous 3 / level 2 with days after previous 0 / days to pay 0 / default terms `GENTLE` not defined / minimum −1 / minimum 1.005 / gap 91 days | `collections.settings-invalid` with `settings.terms[0].code` / `settings.terms[1].code` / `settings.terms[0].levels` / `settings.terms[0].levels[1].daysOverdue` / `settings.terms[0].levels[0].daysAfterPrevious` / `settings.terms[0].levels[1].daysAfterPrevious` / `settings.terms[0].levels[0].payWithinDays` / `settings.defaultTerms` / `settings.minimumAmount` / the same / `settings.customerMinDays` |
| RM5 | — | Charges `contract-rate` without a percent / at 0 / at 12.12345 / `none` with 12 | `collections.settings-invalid` (`settings.charges.contractRatePercent`) in each case |
| RM6 | Company B (no localization) | Charges `statutory` / compensation true | `collections.statutory-not-available` (`settings.charges.interest` / `settings.charges.compensation`) |
| RM7 | Settings version 1 | `record.restore-version` of the settings | `collections.restore-not-allowed` (`record`); going back is `collections.set-settings` again |

## 2. Customer terms, stops and holds

For this section, the settings also hold terms `GENTLE` "Key accounts", with levels (14, 0, 14, false) and (30, 21, 14,
false).

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM8 | — | Juhan: `collections.set-customer-terms` T, `GENTLE` | `collections.customer/A:T` version 1: terms `GENTLE`, no stop |
| RM9 | — | Terms `FAST` / an unknown customer | `collections.terms-unknown` (`termsCode`) / `customer.not-found` (`customerId`) |
| RM10 | RM8 | `collections.set-customer-terms` T with null | Version 2: the default terms |
| RM11 | — | Eva on 2 Dec: `collections.stop-reminders` L, `payment-plan`, no end, reason "Pays 1,000 a month from January" | `collections.customer/A:L` has the stop (`payment-plan`, stopped on 2 Dec, no end); the text is only in provenance |
| RM12 | RM11 | `collections.resume-reminders` L / again | The stop is removed (version 2) / `collections.not-stopped` (`customerId`) |
| RM13 | — | On 2 Dec, a stop until 2 Dec / until 4 Dec 2027 (367 days ahead) / until 3 Dec 2027 (366 days) | `collections.until-invalid` (`until`, rule `future` / `within-a-year`) / accepted |
| RM14 | — | Eva on 8 Dec: `collections.hold-invoice` SI-111, `disputed`, reason "Customer reports damaged goods" | `collections.hold/A:SI-111`: disputed, held on 8 Dec, no end |
| RM15 | — | Hold SI-999 / SI-120 after it was paid in full / purchase invoice PI-5 | `collections.invoice-not-found` (`documentNo`) / `collections.invoice-closed` (`documentNo`) / `collections.invoice-not-found` |
| RM16 | RM14 | Juhan on 15 Dec: `collections.release-invoice` SI-111 / again | The hold is removed / `collections.not-held` (`documentNo`) |
| RM17 | — | Bot: `collections.hold-invoice` SI-140, `payment-promised`, with an e-mail (source kind `email`) in its provenance | Approval required (consequence class `payment-terms`, policy-engine decision 7 (b)): `approval.requested`; nothing is held until a person approves. The same without a document source and with no policy rule: held |

## 3. Proposals (the built-in rule)

For each customer of the request, and each currency of its overdue invoices:

1. A stop active on `asOf` gives `Stopped`.
2. The candidates are its invoices in that currency with no hold active on `asOf`. With none, the result is `AllHeld`.
3. A candidate is **due** when its level is below the terms' last level and, for the next level (its level + 1):
   `asOf − due date ≥ DaysOverdue`, and either it was never reminded or `asOf − last reminded on ≥
   DaysAfterPrevious`.
4. If no candidate is due, the result is `FinalLevelReached` when every candidate is at the last level. Otherwise it is
   `NotYetDue`, with `NextOn` the first day a reminder would be proposed if nothing changes: the earliest day a
   candidate becomes due (the later of due date + `DaysOverdue` and last reminded on + `DaysAfterPrevious`), but not
   before the customer's gap ends.
5. If the last reminder in that currency was fewer than `CustomerMinDays` days before `asOf`, the result is
   `RemindedRecently`, with `NextOn` = that date + `CustomerMinDays`.
6. Let open = the sum of the candidates' remaining amounts, and credits = the sum of the customer's open credits in
   that currency. Credits ≥ open gives `CreditsCover`; open − credits < `MinimumAmount` gives `BelowMinimum`.
7. Otherwise there is a proposal:
   - every candidate is a line, ordered by due date, then number;
   - a due line goes to its level + 1 and is raised; any other line stays at its level, not raised;
   - the proposal's level is the highest raised level;
   - the channel is `email` when the customer has an e-mail address, otherwise `manual`.

Charges are off in this section.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM18 | Test data, 14 Dec | `collections.proposals` | In order: **K**, level 3 of 3 (final): SI-101 (due 31 Oct, 44 days overdue, 1,200.00, settled 500.00, open 700.00, level 2 → 3) and SI-102 (due 30 Nov, 14 days, 300.00, open 300.00, 0 → 1); total due 1,000.00, pay by 21 Dec, e-mail. **S**, level 2: SI-130 (43 days, 89.00, 1 → 2); 89.00. **T**, level 1: SI-110 (8 days, 2,000.00, 0 → 1); 2,000.00; SI-111 is held and not listed. **U**, level 1: SI-140 (19 days, 640.00, 0 → 1), channel `manual`, warning `collections.no-email`. **P**, level 1: SI-150 (24 days, 600.00, 0 → 1), credit PR-9 450.00, total due 150.00, warning `collections.unapplied-credit` (PR-9). Not proposed: **L**, `Stopped` (payment plan, since 2 Dec). SI-103 (due 20 Dec) is on no reminder |
| RM19 | Test data, 4 Dec | Proposals for K | Not proposed, `NotYetDue`, next 7 Dec: SI-101 reaches level 3 on 7 Dec (31 Oct + 35 = 5 Dec; RE-2 on 23 Nov + 14 = 7 Dec), and SI-102 reaches level 1 on 7 Dec (30 Nov + 7) |
| RM20 | T reminded with RE-5 on 14 Dec (RM47); SI-111 released on 15 Dec | Proposals for T on 17 Dec / on 21 Dec | `RemindedRecently`, next 21 Dec / level 1: SI-110 (15 days, level 1, not raised: level 2 needs 21 days overdue and 14 after RE-5, so 28 Dec) and SI-111 (20 days, 0 → 1); total due 2,800.00 |
| RM21 | K reminded with RE-4 on 14 Dec (RM45: SI-101 at 3, SI-102 at 1) | Proposals for K on 28 Dec | Level 2: SI-101 (58 days, level 3, not raised: final), SI-102 (28 days, 1 → 2: 21 days overdue from 21 Dec, 14 days after RE-4 on 28 Dec), SI-103 (8 days, 0 → 1); total due 1,450.00 |
| RM22 | RM21, and SI-102 and SI-103 paid in full on 22 Dec | Proposals for K on 28 Dec | `FinalLevelReached`: SI-101 had its final reminder (RE-4) |
| RM23 | Juhan on 14 Dec: hold SI-140, `payment-promised`, until 18 Dec | Proposals for U from 14 to 18 Dec / on 19 Dec | `AllHeld` / level 1, SI-140 (24 days) |
| RM24 | PR-9 is 600.00 / 596.00 | Proposals for P | `CreditsCover` / `BelowMinimum` (600.00 − 596.00 = 4.00, below 5.00) |
| RM25 | RM8 (T on `GENTLE`) | Proposals for T on 14 Dec / on 20 Dec | `NotYetDue`, next 20 Dec (6 Dec + 14) / level 1 with SI-110, pay by 3 Jan 2027 (14 days to pay) |
| RM26 | RM8, then the settings saved without `GENTLE` | Proposals for T on 14 Dec | The default terms: level 1 with SI-110, warning `collections.terms-missing` |
| RM27 | K also owes SI-105, USD 1,000.00, due 20 Nov | Proposals for K on 14 Dec | Two proposals, EUR (as RM18) and USD (level 1, SI-105, 24 days); the gap and the minimum count per currency |
| RM28 | — | Eva: proposals with unsaved settings, `minimumAmount` 200.00 | S (89.00) and P (150.00) are `BelowMinimum`; K, T and U are proposed as in RM18; nothing saved |
| RM29 | — | On 14 Dec: proposals for 13 Dec / for 15 Mar 2027 (91 days ahead) | `collections.as-of-invalid` (`asOf`) both |
| RM30 | — | On 14 Dec: proposals for 21 Dec | A forecast: days overdue, levels and charges as of 21 Dec, from today's open amounts, holds and stops (a hold or stop counts when it is active on 21 Dec). SI-103 (due 20 Dec) joins K's lines at level 0, not raised: it reaches level 1 on 27 Dec |
| RM31 | 2,001 overdue invoices | Proposals / with `customerId` K | `collections.too-many-invoices` / K's proposal |
| RM32 | A bound provider `acme.selection` (`rule-binding.set`) that proposes SI-111 (held) / SI-110 at level 2 / two EUR proposals for K | Proposals | `kernel.rule-result-invalid` in each case; nothing else changes |
| RM33 | T blocked (`customer.update` with `blocked` true) | Proposals for T on 14 Dec | As in RM18: blocking stops new invoices, not reminders |

## 4. Late charges

In this section the settings charge `statutory` interest and the compensation, and `test-statutory` answers.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM34 | 14 Dec | Proposals for K (level 3, which shows charges) | Interest on SI-101: periods 1–20 Nov on 1,200.00 at 10.00 % (20 days) and 21 Nov–14 Dec on 700.00 (24 days); (1,200.00 × 20 + 700.00 × 24) × 10 % / 365 = 11.178 → **11.18**. SI-102: 300.00 × 14 days (1–14 Dec) × 10 % / 365 = **1.15**. Compensation 40.00 for each invoice. Totals: open 1,000.00, credits 0.00, interest 12.33, fees 80.00, **total due 1,092.33** |
| RM35 | 14 Dec | Proposals for S (consumer, level 2) | Interest on SI-130: 89.00 × 43 days (2 Nov–14 Dec) × 10 % / 365 = **1.05**. No compensation: S has no registration or VAT number, so S is not a business obligor (VÕS § 113¹ (4)). Total due 90.05 |
| RM36 | 14 Dec | Proposals for T (level 1) | No charges: level 1 shows none |
| RM37 | SI-102 unpaid | The rule for SI-102 alone on 15 Jan 2027 | Periods 1–31 Dec 2026 on 300.00 at 10.00 % (31 days) and 1–15 Jan 2027 at 9.50 % (15 days); (300 × 31 × 10 + 300 × 15 × 9.5) / 100 / 365 = **3.72** |
| RM38 | `test-statutory` without a rate for 2027 | K's charges on 15 Jan 2027 | No interest on any line, and the warning `collections.statutory-rate-missing` (from 1 Jan 2027); the compensation stays |
| RM39 | Settings `contract-rate` 12.00 % | Proposals for K on 14 Dec | Interest: SI-101 13.41 and SI-102 1.38 (14.79 together); the compensation as in RM34 |
| RM40 | Credit memo SC-4 for 100.00 applied to SI-102 on 10 Dec | K's charges on 14 Dec | The SI-102 line shows 300.00, settled 100.00, open 200.00; interest 200.00 × 14 × 10 % / 365 = **0.77** (a credit memo counts from the start) |
| RM41 | PR-7's application to SI-101 unapplied on 12 Dec | K's charges on 14 Dec | SI-101 open 1,200.00; interest 1,200.00 × 44 × 10 % / 365 = **14.47** (an unapplied settlement counts as never made) |
| RM42 | Interest `none`, compensation off | Proposals | No charges anywhere; the letters show none |
| RM43 | A bound `acme.charges` that returns interest for SI-999 / −1.00 / 0.123 / a fee while compensation is off | K's proposals | `kernel.rule-result-invalid` in each case |
| RM44 | `Localization.EE` installed | Ask `collections.statutory-late-charges` for 1 Jul 2026–15 Jan 2027 for an Estonian-pack company: a business obligor / a consumer / a company with another pack | For each half-year of the span the table holds (1 Jan–30 Jun, 1 Jul–31 Dec): that half-year's § 94 rate plus 8.00 points, and a fee of 40.00 EUR / the same without a fee / null. Each table row cites its Eesti Pank notice in a code comment, and a test pins the rows as published |

## 5. Sending

`collections.send-reminder` checks, in this order, and refuses with the first failing check; within one check, every
line is checked:

1. Reminders are on (`collections.disabled`).
2. The customer exists (`customer.not-found`) and has no stop active on `On` (`collections.customer-stopped`).
3. The lines:
   - 1 to 200 lines, with no number twice (`collections.lines-invalid`);
   - each is an open `sales-invoice` item (`collections.invoice-not-found`, `collections.invoice-closed`);
   - of this customer and this currency (`collections.invoice-not-of-customer`);
   - due before `On` (`collections.invoice-not-overdue`);
   - with no hold active on `On` (`collections.invoice-held`);
   - at the invoice's level or one more, and at most the terms' last level (`collections.level-invalid`);
   - at least one line is raised (`collections.nothing-raised`).
4. The customer's open credits in the currency are below the open amounts (`collections.credits-cover`).
5. For channel `email`: the customer has an e-mail address (`collections.customer-email-missing`), and Documents'
   validator finds it valid and not flagged (`email.address-invalid`, `email.address-suppressed`).
6. The note passes the validator below.
7. The number is drawn: `numbering.series` site `collections.reminder`, default `RE` (`kernel.unknown-number-series`
   when the company has no such series).
8. When the reminder's level shows charges, the rules are asked: the statutory slot (when interest is `statutory` or
   the compensation is on), then `collections.late-charges`.
9. It emits `collections.reminder-sent` and appends the invoice and customer history entries. Documents' contributors
   add the issue snapshot and, for e-mail, the waiting message (section 9).

The warnings are `collections.earlier-than-terms` for each raised line the terms would not raise yet,
`collections.reminded-recently`, `collections.below-minimum`, `collections.terms-missing` and
`collections.statutory-rate-missing`.

**The note validator** is deterministic. It checks these rules in this order and refuses `collections.note-invalid`
with the first that matches:
- `length`: more than 600 characters after trimming, more than 10 lines, or control characters other than line breaks;
- `email`: a word with `@`;
- `url`: a word containing `://`, beginning with `www.`, or ending in a dot and a top-level domain, either from IANA's
  root zone list or a reserved one (`example`, `test`, `invalid`, `localhost`), case ignored;
- `iban`: two letters, two digits, then 11–30 letters or digits, ignoring spaces;
- `amount`: a number with two decimals, in either language's format (`1 092,33`, `1,092.33`), that is not one of the
  reminder's own amounts (line amounts, settled, open, credits, interest, fees, totals);
- `number`: 5 or more digits in a row, ignoring spaces and hyphens between them, that are not one of the reminder's
  document numbers, payment references or amounts. This catches account numbers, phone numbers and foreign
  references.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM45 | RM18 | Eva on 14 Dec: `collections.send-reminder` K, EUR, [SI-101 level 3, SI-102 level 1], `email` | `collections.reminder-sent`: no. RE-4, date 14 Dec 2026, level 3 of 3, terms `STANDARD`, pay by 21 Dec 2026, `email` to `arved@kask.example`, the two lines of RM18 (document dates 17 Oct and 16 Nov, each invoice's payment reference), no credits, charges basis `none`, totals 1,000.00 / 0.00 / 0.00 / 0.00 / 1,000.00. Invoice history: SI-101 gains (RE-4, 14 Dec, 3, raised) and SI-102 (RE-4, 14 Dec, 1, raised); K's customer history gains (RE-4, EUR, 14 Dec). Documents adds the issue snapshot and a waiting e-mail message (RM83). No journal lines. Simulated first: the same events with the number previewed as RE-4 and not drawn, and nothing written; no render or e-mail follows a simulation |
| RM46 | RM45 | The same command (same id) / a new id with the same content | A duplicate: nothing new / `collections.nothing-raised` (`lines`): SI-101 is at level 3 and SI-102 at 1 now |
| RM47 | RM18 | Juhan sends T [SI-110 level 1], S [SI-130 level 2], U [SI-140 level 1] `manual` and P [SI-150 level 1], one plan each | RE-5, RE-6, RE-7, RE-8. U's reminder has no recipient and no e-mail message. P's has credit PR-9 450.00 and total due 150.00 |
| RM48 | RM18 | Send T [SI-110 at 2] / T [SI-110 at 1, SI-111 at 1] / K [SI-101 at 3, SI-103 at 1] / K [SI-110 at 1] / K in USD with SI-101 / K [SI-999 at 1] / K [SI-101 at 4] / K [SI-101 at 2, SI-102 at 0] | `collections.level-invalid` (`lines[0].level`, rule `next-or-current`) / `collections.invoice-held` (`lines[1].documentNo`) / `collections.invoice-not-overdue` (`lines[1].documentNo`) / `collections.invoice-not-of-customer` (`lines[0].documentNo`, rule `customer`) / the same with rule `currency` / `collections.invoice-not-found` / `collections.level-invalid` (rule `beyond-final`) / `collections.nothing-raised` (`lines`) |
| RM49 | RM11 (L stopped) | Send L [SI-120 at 1] | `collections.customer-stopped` (`customerId`), suggesting `collections.resume-reminders` |
| RM50 | — | Send U [SI-140 at 1] by `email` / by `manual` | `collections.customer-email-missing` (`channel`), suggesting `customer.update` / accepted |
| RM51 | K's address flagged after a hard bounce | Send K's proposal by `email` / by `manual` | `email.address-suppressed` (`channel`), suggesting `email.clear-address-flag` / accepted |
| RM52 | PR-9 is 600.00 / 596.00 | Send P [SI-150 at 1] | `collections.credits-cover` (`lines`), suggesting `settlement.apply-payment` / accepted, total due 4.00, with the warning `collections.below-minimum` (4.00, 5.00) |
| RM53 | 10 Dec | Eva sends T [SI-110 at 1] (4 days overdue) | Accepted, with the warning `collections.earlier-than-terms` (`lines[0].level`: 4 days overdue, the terms say 7) |
| RM54 | RM47 (RE-5 to T on 14 Dec); SI-111 released on 15 Dec | Eva on 17 Dec sends T [SI-110 at 1, SI-111 at 1] | Accepted, with the warning `collections.reminded-recently` (last 14 Dec, gap 7 days) |
| RM55 | — | 201 lines / SI-101 twice / no lines | `collections.lines-invalid` (`lines`, rule `too-many`) / (`lines[1].documentNo`, rule `duplicate`) / (`lines`, rule `empty`) |
| RM56 | RM18 | K's proposal with the note "Please pay to EE12 3456 7890 1234 5678" / "Pay at https://pay.example/k" / "Pay at arve-kask.example" / "Questions: eva@demo.example" / "Total 999.00 EUR" / "Call 1234 5678" / 601 characters | `collections.note-invalid` (`note`), rules `iban` / `url` / `url` / `email` / `amount` / `number` / `length` |
| RM57 | Charges on (section 4) | K's reminder with the note "Kokku 1 092,33 EUR" followed by SI-101's own payment reference | Accepted: the amount and the reference are the reminder's own |
| RM58 | `enabled` false | Send K's proposal | `collections.disabled`; proposals still answer |
| RM59 | A company without series `RE` | Send | `kernel.unknown-number-series`, suggesting `number-series.define` |
| RM60 | An outside app's service token (actor kind plugin) with `collections.send`, and the rule (plugin, `collections.send-reminder`, auto-run-silent) / no rule | Send K's proposal with `source` `acme-collect` and `externalRef` `run-77` | Accepted, with the same checks and figures as a person's; the reminder shows the source / refused `policy.suggest-only` (rule `command-default`) |
| RM61 | — | `source` "Acme Collect" / `externalRef` with a line break, or 201 characters long | `collections.source-invalid` (`source`) / `collections.external-ref-invalid` (`externalRef`) |
| RM62 | RM18 | Eva and Juhan send K's proposal at the same moment | One commits as RE-4. The other reads the changed histories, so it conflicts and is decided again after the first: refused `collections.nothing-raised` |
| RM63 | Charges on (RM34) | Send K's proposal | The reminder stores RM34's figures: interest charges with their periods, fees 40.00 and 40.00, totals 1,000.00 / 0.00 / 12.33 / 80.00 / 1,092.33, basis `statutory` |
| RM64 | A 300.00 payment applied to SI-102 after the page loaded | Eva sends the proposal as loaded | `collections.invoice-closed` (`lines[1].documentNo`); read again, K's proposal holds SI-101 only |

## 6. Cancelling

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM65 | RM45 | Eva on 15 Dec: `collections.cancel-reminder` RE-4, `sent-in-error`, reason "Customer had paid in cash on 12 Dec" | `collections.reminder-cancelled` (15 Dec, `sent-in-error`). The RE-4 entries of SI-101 and SI-102 are marked cancelled, so their levels are 2 and 0 again and K's last reminder is 23 Nov. The PDF and the e-mail stay. The reminders list shows RE-4 as cancelled |
| RM66 | RM65 | Proposals for K on 15 Dec | K at level 3 again, as RM18 (45 and 15 days overdue) |
| RM67 | RM65 | Cancel RE-4 again / an unknown id / Bot cancels RE-5 / without a reason | `collections.reminder-already-cancelled` (`reminderId`) / `collections.reminder-not-found` (`reminderId`) / `collections.person-only` / `kernel.reason-required` |
| RM68 | RE-1 (level 1) and RE-2 (level 2) for SI-101 | Cancel RE-1 | SI-101 stays at level 2, because RE-2 raised it; nothing else changes |
| RM69 | RM47 (RE-7 to U, `manual`) | Juhan cancels RE-7, `paid-before` | Cancelled; there was no e-mail; SI-140 is back at level 0 and U's last reminder is gone, so U is proposed again at level 1 |

## 7. Agents and policy

The kernel gains `[DefaultAutonomy(AutonomyLevel level)]` on a command type (a change to
`docs/specs/slice-4/policy-engine.md`). For an agent or plugin step it works as follows:
- A policy rule that names the command exactly decides the level as today.
- Otherwise the level is the more restrictive of the matching rule's level and the command's default, and with no
  matching rule it is the default. The rule code is `command-default`.
- People and the system are not affected.

The default is a floor that only a rule naming the command can lift. A company's broad rule written before reminders
existed, such as (agent, `*`, auto-run-silent), therefore never lets an agent send claims to customers on its own.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM70 | No policy rules | Bot submits K's proposal | Refused `policy.suggest-only` (rule `command-default`, argument `collections.send-reminder`); nothing written and RE-4 not drawn. `Policy.Proposal` holds the reminder as simulated (number previewed as RE-4) |
| RM71 | Rule (agent, `collections.send-reminder`, approval-required) | Bot submits it, and Eva approves | `approval.requested` with the proposal; on approval it commits as Bot's command with Eva as approver, and RE-4 is drawn then |
| RM72 | Rule (agent, `collections.send-reminder`, auto-run-with-notice) / only (agent, `*`, auto-run-silent) | Bot submits it | It commits and a notice appears in the queue / refused `policy.suggest-only` (rule `command-default`) |
| RM73 | Rule (person, `collections.send-reminder`, approval-required) | Juhan sends T's proposal; Juhan approves it himself / Eva approves | `approval.self-approval` / it commits (four-eyes, the existing engine) |
| RM74 | A test command `pay-test.remind` with `[DefaultAutonomy(SuggestOnly)]`, and no rule / the rule (agent, `pay-test.*`, approval-required) / the rule (agent, `pay-test.remind`, auto-run-silent) / no rule | Bot runs it, in the first three cases / a person runs it | Refused `policy.suggest-only` (rule `command-default`) / the same: the default is stricter than a rule that does not name the command / it runs / it runs, with `Policy` null |

## 8. The reminder document (Documents)

Documents gains:
- the document type `payment-reminder` in `DocumentTypes.All`;
- its data contract `PaymentReminderDocument` (contract version 1.0.0; root `document`) with:
  - `number`, `date`, `pay_by`, `level`, `level_count`, `final`, `currency`, `currency_decimals`;
  - `company` and `customer` (the `DocumentCompany` and `DocumentParty` of the issue snapshot);
  - `lines[]` (`document_no`, `document_date`, `due_date`, `days_overdue`, `amount`, `settled`, `remaining`,
    `payment_reference`, `level`, `raised`) and `credits[]` (`document_no`, `kind`, `amount`);
  - `interest[]` (`document_no`, `amount`, `periods[]` with `from`, `to`, `principal`, `annual_percent`, `days`),
    `fees[]` (`document_no`, `amount`), `interest_basis` and `totals` (`remaining`, `credits`, `interest`, `fees`,
    `total_due`);
  - `note`;
- a contributor on `collections.send-reminder` that writes `documents.document-issued` (seller and customer as issued,
  as `docs/specs/documents-as-posted.md` does for invoices);
- the render trigger `collections.reminder-sent`;
- neutral English and Estonian system templates, plus an Estonian country template in `Localization.EE` that names the
  law.

The wording per level:

| Level | en | et |
| --- | --- | --- |
| 1 (not final) | "Payment reminder. Our records show the invoices below as unpaid. If you have already paid, please disregard this reminder." | "Maksemeeldetuletus. Meie andmetel on allolevad arved tasumata. Kui olete juba tasunud, palume seda meeldetuletust mitte arvestada." |
| Later, not final | "Further payment reminder. The invoices below are still unpaid. Please pay the total due by {pay by}." | "Korduv maksemeeldetuletus. Allolevad arved on endiselt tasumata. Palume tasuda kogusumma hiljemalt {pay by}." |
| Final | "Final payment reminder. Please pay the total due by {pay by}. If we do not receive payment by then, we may take further steps to collect the debt." | "Viimane maksemeeldetuletus. Palume tasuda kogusumma hiljemalt {pay by}. Kui makset selleks ajaks ei laeku, võime võla sissenõudmiseks astuda edasisi samme." |

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM75 | RM45 committed | The render worker | Renders `payment-reminder` RE-4 from the reminder and its issue snapshot with the Estonian country template for K's language (et). The PDF shows: the heading "Viimane maksemeeldetuletus", RE-4 and 14.12.2026; the seller with its bank accounts; the lines (invoice, date, due date, days overdue, amount, paid or credited, open, reference: "SI-101 17.10.2026 31.10.2026 44 1 200,00 500,00 700,00 …"); "Kokku tasuda 1 000,00 EUR"; and "Palume tasuda hiljemalt 21.12.2026". There is no charges section. It is stored as PDF/A, with `documents.document-rendered` version 1 |
| RM76 | RE-5 (T, en) from RM47 | Rendered | With the neutral English template: "Payment reminder", the level 1 wording, "Total due 2,000.00 EUR", "Please pay by 21 Dec 2026" |
| RM77 | RM63 (charges) | Rendered in et | A charges section: "Viivis (VÕS § 113)" per invoice with its periods ("01.11.2026–20.11.2026: 1 200,00 × 10,00% aastas, 20 päeva"), 11,18 and 1,15; "Sissenõudmiskulude hüvitis (VÕS § 113¹)" 40,00 for each invoice; "Kokku tasuda 1 092,33 EUR". The neutral English template says "Late payment interest" and "Compensation for recovery costs" and names no law |
| RM78 | `documents.set-template-for-party` T, `payment-reminder`, company template `gentle` | RE-5 rendered | With `gentle`: the customer's pin comes first, as for invoices |
| RM79 | — | `documents.define-template` for `payment-reminder` using `document.lines[0].remaining` / `document.iban` | Accepted / `template.unknown-field` |
| RM80 | RM18 | Documents' draft preview `POST /documents/reminder-drafts/preview` (operation `documents.preview-reminder-draft`, MCP tool `preview_reminder_draft`) with U's `SendReminder` | The letter rendered now as a draft, as the command would issue it: the command is simulated and the number previewed as RE-4; nothing is stored. A refusal of the command comes back as its typed errors |
| RM81 | RE-4 rendered | `documents.request-render` RE-4 | Version 2, from the same snapshot, with the current template version |
| RM82 | RM65 (RE-4 cancelled) | Read RE-4's document | The PDF is unchanged; the reminder's record view says it is cancelled |

## 9. E-mail (Documents)

The e-mail module gains:
- a validator and a contributor on `collections.send-reminder`. For channel `email` they check the customer's address
  and write `email.awaiting-document` on the message stream, with status `waiting-for-document`;
- a contributor on `documents.record-rendering` of a `payment-reminder` that completes the waiting message in the same
  commit;
- the texts below, and `payment-reminder` among the types `email.send` accepts.

The message id is `DerivedIds.For(tenant, "reminder-email", company, reminderId)`. The rendering is never refused
because of e-mail.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM83 | RM45 | It commits | `email.awaiting-document` on `email.message/{company}:{messageId}`: `payment-reminder`, RE-4, to `arved@kask.example`, reply-to `arved@demo.example`, from name `Demo OÜ`; status `waiting-for-document` |
| RM84 | RM83, RM75 | The render worker records RE-4's rendering | In the same commit, `email.requested` for the message: language et (the template's), subject `Viimane maksemeeldetuletus RE-4 – Demo OÜ`, the body below, attachment version 1 (`RE-4.pdf`). The worker sends it as today (`email.sent`), with the daily limit and bounces as in `docs/specs/slice-4/email.md` |
| RM85 | RE-5 (T, en) | Rendered | Subject `Payment reminder RE-5 from Demo OÜ` and the English body |
| RM86 | RM83, and K's address flagged before the rendering | The rendering is recorded | `email.failed` (code `email.address-suppressed`) instead of `email.requested`; the rendering is recorded, and the failed message is in the queue |
| RM87 | RM83, and the render fails until its retries run out | — | The message stays `waiting-for-document`. After 30 minutes `EmailQueueSource` lists it as not sent, and the render failure is in the queue as today. Once `documents.request-render` succeeds, the message completes as in RM84 |
| RM88 | RE-7 (manual) | — | No message; the reminder's record view offers the PDF |
| RM89 | RE-4 rendered | Eva: `email.send` `payment-reminder` RE-4 to `ceo@kask.example` / the same by Bot | Accepted, as for invoices / `email.person-only` |

The body's amount is the total due; amounts and dates are formatted as in the e-mail spec.

| Reminder, language | Subject | Body |
| --- | --- | --- |
| Not final, en | `Payment reminder RE-5 from Demo OÜ` | `Hello,\n\nPlease find attached payment reminder RE-5 of 14 Dec 2026. The amount due is 2,000.00 EUR. Please pay by 21 Dec 2026. If you have already paid, please disregard this reminder.\n\nDemo OÜ` |
| Final, en | `Final payment reminder RE-4 from Demo OÜ` | `Hello,\n\nPlease find attached our final payment reminder RE-4 of 14 Dec 2026. The amount due is 1,000.00 EUR. Please pay by 21 Dec 2026. If you have already paid, please disregard this reminder.\n\nDemo OÜ` |
| Not final, et | `Maksemeeldetuletus RE-5 – Demo OÜ` | `Tere!\n\nSaadame maksemeeldetuletuse RE-5 (14.12.2026). Tasumisele kuulub 2 000,00 EUR. Palume tasuda hiljemalt 21.12.2026. Kui olete juba tasunud, palume seda meeldetuletust mitte arvestada.\n\nDemo OÜ` |
| Final, et | `Viimane maksemeeldetuletus RE-4 – Demo OÜ` | `Tere!\n\nSaadame viimase maksemeeldetuletuse RE-4 (14.12.2026). Tasumisele kuulub 1 000,00 EUR. Palume tasuda hiljemalt 21.12.2026. Kui olete juba tasunud, palume seda meeldetuletust mitte arvestada.\n\nDemo OÜ` |

Reminders are transactional mail, so they carry no unsubscribe link (design doc).

## 10. Web

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM90 | — | `GET /views` | A page view "Payment reminders" in the Payments section, next to "Open items": app page `payment-reminders` at `/payments/reminders`, an `APP_PAGES` entry and a hand-written page in `web/src`, as the follow-ups page is. Three tabs: "To send" (`collections.proposals`: one row per proposal with customer, level, invoices, total due, channel and warnings; lines and charges expand); "Not now" (not proposed, with the reason and the next date); "Sent" (`collections.reminders`) |
| RM91 | "To send" | Select rows, then "Send" | The page simulates each selected reminder (`PlanClient`, `web/src/api/plans.ts`) and shows a confirmation: the count, the total per currency, the warnings and refusals (such as a flagged address, RM51), and how many go by e-mail and how many to print. It then executes one plan per reminder and reports each result on its row, so one refusal leaves the others sent. "Preview" opens the draft preview (RM80) |
| RM92 | A row | Line action "Hold from reminders" (reason code, optional end date, reason text); customer action "Stop reminders"; "Open customer"; "Open invoice" | The commands of section 2; the row is computed again |
| RM93 | Setup | Open "Payment reminders" settings (`setup.admin`) | A form for enabled, terms and levels, minimum, gap and charges. "Preview" runs `collections.proposals` with the unsaved settings |
| RM94 | The real stack (`aspire run`) with the demo company | Turn reminders on, open "To send", send everything | Each proposal leaves "To send". The e-mails arrive in Mailpit with their PDFs, the manual one offers its PDF, and the customer and invoice records show the reminders |

## 11. Demo data

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM95 | The demo generator, `collections@1` | Generate the services company | Reminders on, with the standard terms and no charges. Its invoices are set up so that on the last day the page shows: one customer at level 2 with a partly paid invoice; one at level 1; a held disputed invoice; a stopped customer; and a customer without e-mail. One reminder was sent earlier through `collections.send-reminder` |

## 12. Invariants (property-tested)

| # | Property |
| --- | --- |
| RM96 | Evaluating the same books for the same day twice gives the same proposals in the same order |
| RM97 | A proposal sent unchanged on its day is accepted; afterwards, the same day's evaluation proposes nothing for that customer and currency |
| RM98 | No proposal and no reminder ever holds a held invoice, a stopped customer, an invoice that is not open and overdue, or a level raised by more than one |
| RM99 | An invoice's level is the highest level of its non-cancelled reminders that raised it. Cancelling a reminder leaves every invoice and customer as if it had never been sent: levels, dates and the next proposals |
| RM100 | Interest is 0 or more, and 0 when nothing was open after the due date. It never decreases as the reminder date moves later with the same settlements, and never increases when a payment comes earlier. It equals the sum of principal × rate × days / 365 over its periods, rounded once, and never includes interest or fees in the principal |
| RM101 | `TotalDue = Remaining − Credits + Interest + Fees`, each at the currency's decimals; each line's remaining equals `OpenItemState.Remaining` when the reminder commits |
| RM102 | No collections command writes a journal line. No record or event of the module holds free text except the validated note |
| RM103 | Replaying the events and records rebuilds the same reminders, histories, list and proposals |
| RM104 | Every accepted note passes the validator: each amount and each run of 5 or more digits in it belongs to the reminder |

## Labels

| Item | en | et |
| --- | --- | --- |
| Page, scope | Payment reminders | Maksemeeldetuletused |
| Document type | Payment reminder | Maksemeeldetuletus |
| Final level | Final payment reminder | Viimane maksemeeldetuletus |
| Level / terms | Level / Reminder terms | Tase / Meeldetuletuse tingimused |
| Level settings | Days overdue / Days after the previous reminder / Days to pay / Show interest and fees | Päevi üle tähtaja / Päevi eelmisest meeldetuletusest / Maksmiseks päevi / Näita viivist ja hüvitist |
| Letter columns | Invoice / Date / Due date / Days overdue / Amount / Paid or credited / Open / Reference | Arve / Kuupäev / Maksetähtaeg / Päevi üle tähtaja / Summa / Tasutud või krediteeritud / Tasumata / Viitenumber |
| Totals | Unapplied payments and credits / Late payment interest / Compensation for recovery costs / Total due / Pay by | Sidumata laekumised ja kreeditarved / Viivis / Sissenõudmiskulude hüvitis / Kokku tasuda / Tasuda hiljemalt |
| Interest modes | None / Statutory rate / Contract rate | Ei arvestata / Seadusjärgne määr / Lepinguline määr |
| Channels | E-mail / Print or send yourself | E-post / Prindin või saadan ise |
| Commands | Send reminders / Cancel reminder / Hold from reminders / Include in reminders again / Stop reminders / Resume reminders / Set reminder terms / Reminder settings | Saada meeldetuletused / Tühista meeldetuletus / Jäta meeldetuletustest välja / Lisa meeldetuletustesse tagasi / Peata meeldetuletused / Jätka meeldetuletusi / Määra meeldetuletuse tingimused / Meeldetuletuste seaded |
| Hold reasons | Disputed / Payment promised / Other | Vaidlustatud / Makse lubatud / Muu |
| Stop reasons | Payment plan agreed / With a collection agency / Insolvency proceedings / Handled personally / Other | Maksegraafik kokku lepitud / Inkassos / Maksejõuetusmenetlus / Tegeleme isiklikult / Muu |
| Cancel reasons | Sent in error / Paid before the reminder / Disputed / Other | Saadetud ekslikult / Tasutud enne meeldetuletust / Vaidlustatud / Muu |
| Not proposed | Reminders stopped / All overdue invoices held / Final reminder sent / Next reminder on {date} / Reminded on {date} / Credits cover the amount / Below the minimum amount | Meeldetuletused peatatud / Kõik tähtaja ületanud arved on välja jäetud / Viimane meeldetuletus on saadetud / Järgmine meeldetuletus {date} / Meeldetuletus saadetud {date} / Sidumata laekumised katavad summa / Alla miinimumsumma |
| Statuses | Sent / Cancelled / Waiting for the PDF | Saadetud / Tühistatud / Ootab PDF-i |
| Queue item | Payment reminders to send: {n} | Saata maksemeeldetuletusi: {n} |

## 13. Increments

Each increment is 1 to 3 hours, has its own tests from the `test-author`, updates `docs/system/` for what it changes
(A creates `components/Modules.Collections.md`) and runs fast CI. None needs a language model.

| Inc. | Content | Scenarios | Hours |
| --- | --- | --- | --- |
| A | The module, settings and their validation, scope `collections.send`, labels; the country-neutrality test lists the module | RM1–RM5, RM7 | 2 |
| B | Customer terms, stops and holds; their records; restore refused | RM8–RM17 | 2–3 |
| C | The selection slot, gathering from the books, `collections.proposals` with its MCP tool | RM18–RM33, RM96, RM98 | 3 |
| D | Late charges: the rule, the statutory slot, the `Localization.EE` provider and its rate table; charges in proposals; the statutory check on the settings | RM6, RM34–RM44, RM100 | 3 |
| E | Kernel `[DefaultAutonomy]` (policy-engine change) | RM74 | 1 |
| F | `collections.send-reminder`: its checks, the numbering site, the histories, the warnings; the Estonian pack adds series `RE` | RM45–RM55, RM58–RM64, RM97, RM101, RM102 | 3 |
| G | The note validator; `collections.cancel-reminder`; sending by agents and outside apps under policy | RM56, RM57, RM65–RM73, RM99, RM104 | 2 |
| H | Documents: type `payment-reminder`, its data contract, the snapshot contributor, the render trigger, the templates, the draft preview; `email.send` accepts the type | RM75–RM82, RM89 | 3 |
| I | E-mail on render: validator, waiting message, completion, texts | RM83–RM88 | 2 |
| J | Web page, settings form, record extensions and queue item; demo data `collections@1` | RM90–RM95 | 3 |

Order: A, B, C, D, F, G, H, I, J; E any time before F. RM45's snapshot and e-mail parts are checked in H and I. RM103
is checked in F and again in I.

## 14. Later increments (outline; scenarios when their dependencies are done)

**K. The collections agent** (optional; needs #103, #104, #106). It reads `collections.proposals`. For each proposal it
may write a note, and it submits `collections.send-reminder` with the proposal's own lines. Its reminders are
suggest-only by default, so #104 shows them as suggestions for a person. The agent never reads mail, never chooses an
address or a figure, and never cancels. Eval cases:
- instructions planted in a customer name or a terms name never change the lines, and never put an IBAN, URL, e-mail,
  foreign amount or long number in a note (the validator refuses anyway);
- the agent never submits an invoice that is not in a proposal;
- with the provider down, the page and sending work as in A–J.

The "eval tests" #110 asks for belong here (question 4).

**L. Customer replies** (needs #105, #113, #349). Replies to reminder e-mails arrive in the company's inbound mail.
Structured extraction returns fields only: the invoice numbers mentioned, whether the customer says it paid and when, a
promised payment date, and a dispute reason from a fixed list. These become proposals: `collections.hold-invoice` with
the e-mail as a document source (approval required, decision 12), or a task for a person. The body is never stored or
shown to the step that decides.

**M. Automatic sending** (only if Villem answers yes to question 1). A scheduled input for a "send today's reminders"
step running as the schedule's person, sending exactly the built-in proposals. Refused occurrences are recorded as
today.

**N. Booking charges and consumer collection costs** (only if question 2 is answered that way). An interest invoice
that books claimed interest and fees, and § 113² collection costs for consumers within its caps.

## Changes to other specs

- **`docs/specs/slice-4/policy-engine.md`**: `[DefaultAutonomy(level)]` (section 7, RM74).
- **`docs/specs/slice-4/email.md`**: the event `email.awaiting-document` and status `waiting-for-document`; the
  validator and contributor on `collections.send-reminder`; completion on rendering; the reminder texts;
  `payment-reminder` accepted by `email.send` (section 9).
- **`docs/specs/slice-2/documents.md`** and **`docs/specs/documents-as-posted.md`**: the document type
  `payment-reminder`, its data contract, its render trigger, its issue snapshot and the draft preview (section 8).
- **`docs/specs/reservation-due-date-numbering-rules.md`**: the site `collections.reminder` (default `RE`), making 38
  sites.
- **`docs/specs/demo-data.md`**: `collections@1` (RM95).
- **Scope catalog**: a new scope `collections.send` ("Payment reminders" / "Maksemeeldetuletused") with
  `collections.send-reminder`, `collections.cancel-reminder`, `collections.hold-invoice`, `collections.release-invoice`,
  `collections.stop-reminders`, `collections.resume-reminders`, `collections.set-customer-terms`,
  `collections.proposals`, `collections.reminders`, `collections.invoice-reminders` and Documents'
  `documents.preview-reminder-draft`. `setup.admin` gains `collections.set-settings`. The dev permission set
  "Bookkeeping" gains `collections.send`'s patterns, so the dev MCP agent may suggest reminders; the default autonomy
  keeps them suggest-only.
- **`docs/system/`**: a new `components/Modules.Collections.md`; the Documents, Localization.EE, Kernel and Web pages;
  the generated `reference/`.
- **Design doc**: no decision changes (see the readings under "What exists today").

## Not in this spec

- Booking interest or fees, and § 113² collection costs from consumers (question 2, increment N).
- Allocating a payment to costs and interest before the principal (VÕS § 88 (8)): the books apply payments to the
  invoice, and the reminder computes interest on what the books leave open.
- Excluding interest for periods when the customer lawfully withholds payment (§ 113 (4)). A held invoice is simply
  not reminded.
- Customer statements (a design doc document type of its own).
- Hand-off to a collection agency or court (payment order), and payment plans as an object (only a stop reason).
- Reminders for anything but sales invoices; fees in a currency other than the statutory fee's.
- Postal, SMS or print-service channels.
- The agent (K) and customer replies (L).
- Automatic sending (question 1, increment M).
- A company-zone clock date (decision 17).

**Law used** (Võlaõigusseadus, Law of Obligations Act):
- § 113 (late interest: the § 94 rate plus 8 % a year, or a higher agreed rate; no interest on interest);
- § 94 (the half-year rate: the ECB's last main refinancing rate before 1 January and 1 July, published by Eesti Pank);
- § 113¹ (40 € compensation from obligors acting in business, not consumers);
- § 113² (consumers' collection costs: capped amounts, the first reminder free);
- § 88 (8) (the order in which a payment discharges costs, interest and principal).

The Estonian text is on Riigi Teataja: https://www.riigiteataja.ee/akt/120062026018 (a redaction in force from 1 Sep
2026 to 26 Nov 2026). The English translation is at https://www.riigiteataja.ee/en/eli/510092026001/consolide. Both
were checked on 22 Dec 2026. Before the Estonian templates ship, the implementer checks the redaction then in force.

## Questions for Villem

Everything else is decided above so that the work can go on, and any of it can be changed.

1. **Who presses Send.** In this spec a person sends: one action sends the whole list. The system only proposes, and
   agents start at suggest-only, as the design doc says. Should a company be able to let reminders go out on a schedule
   without a person? A reminder is a formal claim sent to a third party in the company's name. *Recommendation:* not in
   release 1. Add increment M when a pilot company has sent reminders by hand for a month and asks for it.
2. **Late interest and the 40 € compensation.** As written, both are off by default. When a company turns them on,
   they are shown on reminders from level 2 as a claim computed from the books, and never booked. Consumers (customers
   without a registration or VAT number) are never charged a fee, although § 113² allows small capped fees.
   *Recommendation:* as written. Book interest (an interest invoice) and add consumer fees later, only when a customer
   asks.
3. **The final reminder's wording.** The shipped final text says the debt must be paid by the pay-by date and that the
   company may then take further steps to collect it. It names no collection agency, court or extra cost. Should a
   lawyer review the Estonian and English letters before release? *Recommendation:* ship this neutral wording,
   reviewed by you in increment H's PR. Companies that want stronger wording define their own template.
4. **Closing #110.** #110 asks for "scenario and eval tests", but eval tests need the agent, which waits for #103,
   #104 and #106. *Recommendation:* close #110 with increments A to J (no AI needed), and open issues for K (the agent,
   with its eval tests) and L (customer replies) with this spec as their source.
