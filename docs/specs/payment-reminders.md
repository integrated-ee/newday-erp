# Payment reminders (#110)

**Goal.** A company with overdue sales invoices sends each customer a correct payment reminder without anyone typing
a figure and without an AI provider. New Day works out from the books which customers to remind today, at which level
and with which invoices; a person checks the list and sends it in one action. Each reminder is a numbered document
rendered from a template (wording per level, language and customer) and e-mailed to the customer, or printed. When the
company claims them, late interest and the fixed compensation for recovery costs are shown, computed by rules the
localization supplies (Estonia: Võlaõigusseadus § 113 and § 113¹). An agent, once one exists, only proposes, through
the same command.

**Status.** Approved spec on `main` (PR #829, 22 Dec 2026), from issue #110 ("Propose and send reminders for overdue
invoices. Reminder levels; tone per customer; uses document pipeline and email"). Revised before the merge after
`code-reviewer`'s review; the orchestrator decided the choices the review left open.

**Issues.** #110 is split (orchestrator, 22 Dec 2026): increments A to J2 (section 13) close it, and none of them needs
a language model or a mailbox. The agent (K) and customer replies (L) get issues of their own, outlined in section 14;
the agent waits for #103, #104 and #106, replies for #105, #113 and #349. The spec uses what #93 and #345 built (SMTP
sending, bounces, the daily limit). Decision rules follow ADR 0041 (#549).

Notation as in `docs/specs/slice-1.md`: **Given** state or commands · **When** a command or a read · **Then** records,
events or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns the same
events, errors and warnings and writes nothing (design rule 3). Commands marked `[RequiresReason]` carry a reason unless
the scenario says otherwise. Dates are company A's (Europe/Tallinn) unless a time is given in UTC.

## What exists today

| Area | What is there | Where |
| --- | --- | --- |
| Open items | Every posted sales invoice opens a receivable item (`payments.open-item/{company}:{documentNo}`, kind `sales-invoice`, party, due date, currency, amount, payment reference). Payments and credit memos settle it (`OpenItemSettled` with a posting date; a settlement may write off part, `SettlementWriteOff`), `settlement.unapply` gives the amount back (`ItemSettlement.UnappliedOn`), `settlement.write-off` closes it. `OpenItemState.Remaining` is what is still owed. List index `payments.open-item-list`, query `open-item.list`. | `src/NewDay.Modules.Payments/PaymentEvents.cs` (`OpenItemOpened`, `OpenItemSettled`, `ItemSettlement`, `OpenItemState`, `OpenItemKinds`), `PaymentCommands.cs`, `OpenAmounts.cs` |
| Aging | The aged receivables report buckets items by days overdue; the home key figures count overdue items. Reads only. | `src/NewDay.Modules.Reporting/Aged.cs` (`AgedRequest`, `AgedItem.DaysOverdue`), `KeyFigures.cs` (`Overdue`, `OverdueCount`) |
| Customers | E-mail, language, blocked, registration and VAT numbers, natural person. A customer is a natural person when `NaturalPerson` says so, or, when it is not set, when it has neither a registration nor a VAT number. A migrated invoice keeps the number it was issued under (`IssuedNo`, #409). | `src/NewDay.Modules.Sales/Customers.cs` (`CustomerState`), `CustomerPersonalData.cs`, `SalesDocuments.cs` (`IssuedNo`) |
| Sales assistant | Drops selling signals for customers with invoices 15 or more days overdue ("Collecting is #110's job"). | `src/NewDay.Modules.SalesAssistant/Gathering.cs` |
| Document output | Two document types, hard-coded: `sales-invoice` and `sales-credit-memo` (`DocumentTypes.All`). The render worker, the handlers and the e-mail handler find a document by type and number. Templates are versioned records checked against the type's data contract (`template.unknown-field`). Selection order: the customer's pinned template (`documents.set-template-for-party`), the company's, then system templates (country, then neutral). The issue snapshot (`documents.document-issued`) holds the seller and the tax texts as posted; the buyer is the posted document's sealed party snapshot. Each rendering is a PDF/A attachment with retention class `source-document`. | `src/NewDay.Modules.Documents/Templates.cs`, `DocumentModel.cs`, `DocumentRenderWorker.cs` (type check at line 154, models built from sales states at lines 361–388), `TemplateSelection.cs`, `AsPosted.cs` (`DocumentIssued`), `DocumentHandlers.cs` (lines 372–387; the retention class at line 316), `Attachments.cs` (`RetentionClasses`) |
| E-mail | `email.send` mails the latest rendered PDF of a posted document to one address. It refuses agents (`email.person-only`, E45) but not plugins. The worker sends through SMTP (Mailpit locally), records bounces, flags addresses and holds messages over the daily limit of 200. Messages not sent after 30 minutes appear in the queue. Only the two sales document types are accepted. | `src/NewDay.Modules.Documents/Email/EmailContracts.cs` (`SendDocumentEmail`, `DocumentEmailRequested`, `EmailFailed`, `EmailStatus`), `EmailHandlers.cs` (the agent check at line 17, document types at lines 288–304), `EmailWorker.cs` (`DocumentEmailWorker`, `EmailQueueSource`), `EmailTransport.cs` |
| Other channels | E-invoices go to an operator, for sales invoices and credit memos only. There is no postal or SMS channel. | `src/NewDay.Modules.EInvoicing` |
| Dates | `[ClockDate]` members get the kernel's UTC date. Reads take "today" in the company's time zone (`ReadScope.Today` = `CompanyTime.Today`; a company without a zone uses the UTC date). In Tallinn the two differ for two to three hours every night. | `src/NewDay.Kernel/PlanRunner.cs` (lines 148, 1084–1085), `src/NewDay.Contracts/Surface/ReadEndpoints.cs` (line 737), `src/NewDay.Kernel.Abstractions/CompanyTime.cs` |
| Derived rows | Synchronous projections keyed by any value, written in the commit transaction. With `SyncProjectionByKeys` the key function sees the stream's state before and after (ADR 0045). A handler reads a row with `Get`, and two commands that change the same row conflict. | `src/NewDay.Kernel.Abstractions/Modules.cs` (`SyncProjection`, `SyncProjectionByKeys`, `SyncFoldInput`) |
| Record history | Every version of a record keeps the command and actor that saved it; `IRecordHistory` lists them. Handlers read versions, not actors. | `src/NewDay.Kernel/ExplainService.cs`, `src/NewDay.Kernel.Abstractions/Reads.cs` (`GetVersion`) |
| Schedules | `schedule.*` commands. `ScheduleRunner` runs due occurrences as the schedule's saver. An `IScheduledInput` fills members that need I/O, or skips with `ScheduledInputResult.Nothing`. | `src/NewDay.Kernel.Abstractions/Schedules.cs`, `src/NewDay.Kernel/Scheduling/ScheduleRunner.cs` |
| Agents and outside apps | `src/` has no agent runner and no language model client. External agents use the generated MCP tools with an agent token whose ceiling is a list of command patterns. An outside app signs in as a service principal, which acts as a plugin. | `src/NewDay.Contracts/Generation/McpToolSchema.cs`, `src/NewDay.Host/Identity/IdentityStartup.cs` (`SeededAgentCommands`), `IdentityDirectory.cs` (line 17) |
| Policy and approvals | Company policy rules per actor kind and command: suggest-only, approval required, auto-run with notice, auto-run silent. Approvals wait in the queue, with four-eyes. Consequence classes raise agents' and plugins' changes that come from documents to approval required. Without a policy record and without a consequence class, no policy check runs at all. | `src/NewDay.Kernel.Abstractions/Policies.cs` (`AutonomyLevel`, `ConsequenceClass`), `src/NewDay.Kernel/Policies/PlanPolicy.cs` (lines 72–79, 296–316) |
| Decision rules | `ProviderSlot.Chained` with a built-in rule, company bindings and refinements; statutory refinements run after the bound provider (`Provide(slot, provider, Refinement.Statutory)`). `numbering.series` picks the series of a new number. | `src/NewDay.Kernel.Abstractions/Hooks.cs`, `Rules.cs`, `Modules.cs` (lines 357–373), `Numbering.cs`, `NumberSeries.cs` |
| Localization | The Estonian pack (module version 1.0.0) defines number series per company. Its providers answer only for their own pack (`PaymentSetupProvider` checks `PackCode`). | `src/NewDay.Localization.EE/EstonianSetup.cs` (`EstonianNumberSeries`), `EstonianLocalizationModule.cs` |
| Reminders | Nothing: no command, record, document type, template or e-mail text. | — |

The design doc already names this feature (`docs/design/documents-reporting-migration.md`, "Document output"): a
payment reminder is a document rendered when `collections.send-reminder` commits, from a series that need not be
gapless, sent by e-mail. Agents may add only a short checked note, sending starts in suggest-only mode, and customer
replies are untrusted input. This spec follows that. Three readings, none of which changes a decision: "policy decides
the reminder level" is the company's reminder terms (decision 5), not the kernel's autonomy policy; the design doc's
`agent_note` is the reminder's `note`; the architecture part lists reminders among scheduled jobs, which happens only
with automatic sending (increment M).

## Test data

Company **A**: Demo OÜ, registry code 12345678, base currency EUR, time zone Europe/Tallinn, the Estonian pack, document
profile with e-mail `arved@demo.example` and phone `+372 0000 0000`, number series `RE` (prefix `RE-`), the Collections
module installed. Its settings are the built-in defaults with `enabled` true unless a scenario says otherwise. People:
**Eva** (`p-eva`), accountant, with `setup.admin`, `collections.send`, `payment.post`, `customer.write` and
`email.send`; **Juhan** (`p-juhan`) with `collections.send` only. Agent **Bot** (`a-bot`, owner Eva) with
`collections.send` and `customer.write`. Outside app **Acme Collect**, a
service principal (actor kind plugin) with `collections.send`. No policy record unless a scenario says so. Company
**B** has no localization and no time zone.

**Statutory test provider.** Tests register a provider `test-statutory` on the statutory slot. For company A it
answers 10.00 % a year for 1 Jul–31 Dec 2026 and 9.50 % for 1 Jan–30 Jun 2027 (reference rates 2.00 % and 1.50 % plus
8 points; test values, not Eesti Pank's), rates known until 30 Jun 2027, and 40.00 EUR per invoice for business
obligors. The real Estonian provider is tested separately (RM44).

**Customers** (EUR, payment terms 14 days, default reminder terms; none has `NaturalPerson` set, so S is a natural
person and the others are business obligors):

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
| SI-102 | K | 16 Nov 2026 | 30 Nov 2026 | 300.00 | migrated; issued no. `2026/457` |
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
   names `collections.send-reminder`). It depends on Kernel, Finance (currencies, party snapshots), Sales (customers,
   posted invoices) and Payments (open items). Documents depends on it, as Documents already depends on Sales, so that
   it can render and e-mail reminders. Collections never references Documents: what only Documents knows (whether an
   address is flagged, the company's phone) reaches it through the provider slot `collections.delivery-facts`, which
   Documents answers. The module is country-neutral and is added to `CountryNeutralityTests.CoreAssemblies`.
2. **What is reminded.** Open items of kind `sales-invoice` whose party is a customer, with an open amount above zero
   and due before the reminder date. The customer's **open credits** in the same currency are its open payments and
   credit memos, less its open customer refunds, never below zero. They are listed and reduce the amount asked for.
   Paid, reversed and written-off invoices are closed and never reminded. Blocked customers are reminded like any other.
3. **One reminder per customer and currency.** It lists every overdue invoice of that customer in that currency that is
   not held, oldest due date first, each under the number the customer knows: its issued number when it has one,
   otherwise its own. The terms' last level is the **final reminder**.
4. **Levels go up one step at a time.** An invoice's level is the highest level among the reminders that raised it and
   were not cancelled (0 = never reminded). Each line is either **raised** (to the invoice's level plus one, never above
   the terms' last level) or **listed** at the level it has. A listed level may be above the terms' last level when the
   customer's terms changed; an invoice at or above the last level is never raised again. The reminder's level is its
   highest raised level. No command skips a level, so no customer gets a final reminder first.
5. **Terms, and tone per customer.** The company keeps named reminder terms in its settings. Each level has: the days
   overdue it needs, the days since the invoice's previous reminder it needs (0 for level 1), the days the customer has
   to pay (the letter's pay-by date) and whether charges are shown. Terms may also carry the interest rate the
   customer's contract sets (decision 9). The built-in terms `STANDARD`:
   - level 1 at 7 days overdue;
   - level 2 at 21 days overdue and 14 days after the previous reminder;
   - level 3 (final) at 35 days overdue and 14 days after the previous reminder;
   - 7 days to pay at every level, charges from level 2, and no contract rate.

   A customer may have other terms (`collections.set-customer-terms`). Together with a template pinned for the customer
   (`documents.set-template-for-party`, which exists), this is the issue's "tone per customer", without a model.
6. **Proposals are computed when read and never stored.** The built-in rule (section 3) runs over the books in
   `collections.proposals`, on the page and for the queue item, for today or a later day. Nothing is written until
   someone sends, so release 1 needs no schedule.
7. **Sending is one command per reminder, with explicit lines.** `collections.send-reminder` names the customer, the
   currency, the invoices with their levels and the channel. It recomputes every figure from the books, draws the
   number and stores the reminder. Anything that protects the customer is a refusal: a held invoice, a stopped
   customer, a skipped level, a closed or not yet overdue invoice, or credits that cover the amount. What only the
   terms say (`collections.earlier-than-terms`, `collections.reminded-recently`) is a warning for a person and a
   refusal for an agent or a plugin: a person may remind earlier with the warning in view; an agent or app follows the
   terms.
8. **Delivery.** Channel `email` sends to the customer's e-mail address on record at that moment. With `manual`, New Day
   only renders the PDF, and the person prints or sends it. The address is not a command member, so no agent, outside
   app or text can redirect a claim to another address in the command (design rule 7). Proposals choose `manual` when
   the customer has no address or Documents reports it invalid or flagged. Before sending, the page shows every
   recipient and marks an address that an agent or an outside app set (`customer.update` is open to them). To send to
   another address, a person uses the existing `email.send` on the rendered reminder.
9. **Late interest** (the built-in rule) is simple interest per invoice. It accrues for each day from the day after the
   due date through the reminder date, on the amount open at the start of that day, at the annual rate in force that
   day; each day is 1/365 of the annual rate, in leap years too. The total is rounded once per invoice to the currency's
   decimals, half away from zero.
   - The rate is the contract rate of the customer's terms when they have one, otherwise the statutory rate
     (decision 11).
   - A credit memo applied to the invoice reduces it from the start, because the credited part was never owed.
   - A payment reduces it from the day after the payment's own posting date, even when it was applied to the invoice
     later; a written-off part, from the day after the settlement's posting date.
   - A settlement that was later unapplied counts as never made.
   - Interest is never charged on interest or fees (no compounding; VÕS § 113 (6)).
   - While the customer has open credits in the currency (an unapplied payment, credit memo or refund), New Day cannot
     tell which debts the law applies them to (VÕS § 88), and it does not allocate them itself. The reminder then
     claims no interest and no fees, with the warning `collections.charges-left-out`; applying them first
     (`settlement.apply-payment`) lets the reminder claim the charges.
10. **Charges are a claim, not a posting.** When the company turns them on, interest and fees appear on reminders whose
    level shows charges; nothing is booked. When the customer pays them, the money is recorded with the existing
    commands (question 2). Once an invoice is paid it leaves the reminders, and its interest and fee are not pursued.
    The compensation is one claim per invoice: every reminder that lists the invoice shows the same fee again, so fees
    never add up across reminders. A fee is claimed only in the statutory fee's currency; a reminder in another
    currency shows no fee and warns `collections.fee-currency`.
11. **The law comes from the localization.** The slot `collections.statutory-late-charges` is a statutory slot, not a
    decision rule (ADR 0041 decision 4), and the core's answer is nothing. `Localization.EE` answers for companies with
    the Estonian pack:
    - the late-interest rate of VÕS § 113 (1): the § 94 rate of the half-year plus 8 points, from a table in the
      module copied from Eesti Pank's notices;
    - the 40 € compensation of § 113¹, for business obligors only (§ 113¹ (4)).

    A customer is a **business obligor** unless it is a natural person by the rule personal data already uses:
    `NaturalPerson` when it is set, otherwise neither a registration nor a VAT number (`CustomerPersonalData`). So a
    sole trader marked as a natural person never gets the fee. `Localization.EE` also adds a statutory refinement to
    `collections.late-charges` that removes any fee for a customer who is not a business obligor, so no company rule
    can add one. If the table lacks a half-year the reminder needs, that reminder gets no statutory interest at all,
    with the warning `collections.statutory-rate-missing`; the rate is never guessed.

    The table is code, so it runs out: the provider says until which day it knows rates. When the company's date is
    past that day, the settings page, the reminders page and the queue warn `collections.rate-table-stale`, and
    reminders claim no statutory interest until a release adds the half-year (RM44a; known limits). No test depends
    on the calendar date: the table's test checks it at a fixed date (RM44).
12. **Holds and stops** are versioned records with a reason code and an optional end date. The free-text reason stays
    in the command's provenance and audit, never in a record a rule reads. It is not sealed and stays after the
    customer's data is erased, and the forms say so (Labels). Holding, releasing, stopping, resuming and setting a
    customer's terms all change when a customer is asked to pay, so they carry the consequence class `payment-terms`:
    when an agent or plugin does one from a document (an e-mail, later), it waits for a person's approval.
13. **Cancelling** a sent reminder is a person's correction. The reminder is marked cancelled, and its invoices' levels
    and the customer's last reminder date return to what they would be without it. The PDF stays, and an e-mail already
    handed to the worker stays sent; an e-mail still waiting for its PDF is closed as failed
    (`collections.reminder-cancelled`). A cancellation is final; to remind again, send a new reminder.
14. **Agents start at suggest-only**, as the design doc says. `collections.send-reminder` declares suggest-only as its
    default for agents and plugins and approval required as the most a policy rule may grant them in release 1 (a
    kernel attribute, section 7; question 1). The default applies also in a company with no policy record. So no agent
    or outside app sends a claim without a person. The only free text anyone (agent or person) may add is the `note`,
    which a validator checks (section 5).
15. **Numbers** come from series `RE`, through a new site `collections.reminder` of the numbering rule. The design doc
    allows a series with gaps, but the kernel draws without gaps anyway. The Estonian pack adds `RE` in its next
    version. A company without the series gets `kernel.unknown-number-series`. The reminder's stream is keyed by its
    number, as a sales document's is, because Documents and e-mail find a document by type and number;
    `collections.cancel-reminder` names the number.
16. **Off until turned on** (`enabled`, default false), as for the sales assistant (its decision 17). While off,
    proposals still preview but sending is refused.
17. **The reminder date is the company's date.** Reads already take "today" in the company's time zone. The commands'
    server-filled `On` takes the same date through a company-zone variant of `[ClockDate]` that the kernel gains in
    increment E. So the proposals and the command agree at any hour (RM45a). A plain `[ClockDate]` stays UTC.
18. **A minimum amount and a gap.** There is no proposal when the amount asked for (open amounts minus credits) is
    below `minimumAmount` (default 5.00, in the reminder's currency), or when the customer had a reminder in that
    currency fewer than `customerMinDays` (default 7) days ago.
19. **Personal data on the reminder.** The reminder carries the customer's party snapshot as of sending (name, codes,
    address, natural person), sealed with the customer's master key like the recipient and the note, so it is erased
    with the customer: a reminder is a letter, not a source document the accounting law keeps. Documents stores a
    rendered reminder with a retention class of its own, `correspondence`, not `source-document`.

## How the design rules apply

- **Commands, not table writes.** Every change is one of the eight commands below. Documents and e-mail react through
  hooks on those commands and through their own internal commands. The open-credits rows are a kernel-written
  projection.
- **Deterministic core.** Handlers and rules are pure. The date is server-filled (the company's date), and the
  proposals for a day are a function of the books and the settings. Rates come from a table in code, not from a fetch.
  No language model takes part in selection, figures or numbering.
- **Simulate.** Every command simulates on the commit path (RM45). The proposals read and the draft preview (RM80)
  compute without writing, and an agent's suggestion is a simulated plan (RM70).
- **Reversals.** What can be undone, and how:

  | What | How it is undone |
  | --- | --- |
  | A sent reminder (the record) | `collections.cancel-reminder`; levels and dates are restored. The cancellation itself is final. |
  | An e-mail still waiting for its PDF | Closed as failed by the cancellation. |
  | An e-mail handed to the worker, or a printed letter | Cannot be undone. A person tells the customer if needed. |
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
  - Reason texts stay in provenance; records hold codes. The terms name is company text shown in the app, never on a
    letter and never read by a rule.
  - The `note` is the only free text that reaches a customer. It is normalised and checked (section 5), HTML-encoded by
    the template engine like every value, and never read by a rule.
  - The recipient comes from the customer record, never from the command.
  - Customer replies are not read in this spec. Increment L adds them through structured extraction, and any hold
    proposed from a reply waits for approval (decision 12).
- **Country-neutral core.** The module names no country, law or authority. The rates, the fee and its limits, the
  Estonian wording and the law citations live in `Localization.EE`.
- **Personal data.**
  - The reminder event's `customer` snapshot, `recipient` and `note` are `[PersonalData("customer",
    nameof(CustomerId))]` with the master key (decision 19). The e-mail module's own copy of an address is not sealed
    yet (#349); the waiting message holds none (section 9).
  - The rendered PDF holds the customer's name and address in the stored file, as an invoice PDF does. It is an
    attachment with retention class `correspondence`; sealing and deleting stored renders is personal-data
    increment 2.
  - Reason texts of holds, stops and cancellations are in provenance and not sealed (decision 12).
  - Nothing logs an address.

## Model

### Records and streams

| Name | Kind | Key | State |
| --- | --- | --- | --- |
| Settings | versioned record | `collections.settings/{company:D}` | `ReminderSettings` (below) |
| Customer | versioned record | `collections.customer/{company:D}:{customer:D}` | `CustomerReminderState(string? TermsCode, ReminderStop? Stop)`, `ReminderStop(StopReason Reason, DateOnly StoppedOn, DateOnly? Until)` |
| Hold | versioned record | `collections.hold/{company:D}:{documentNo}` | `InvoiceHoldState(InvoiceHold? Hold)`, `InvoiceHold(HoldReason Reason, DateOnly HeldOn, DateOnly? Until)` |
| Invoice history | versioned record (bookkeeping) | `collections.invoice-history/{company:D}:{documentNo}` | `InvoiceReminderHistory(IReadOnlyList<InvoiceReminderEntry> Entries)`, `InvoiceReminderEntry(string ReminderNo, DateOnly On, int Level, bool Raised, bool Cancelled)` |
| Customer history | versioned record (bookkeeping) | `collections.customer-history/{company:D}:{customer:D}` | `CustomerReminderHistory(IReadOnlyList<CustomerReminderEntry> Entries)`, `CustomerReminderEntry(string ReminderNo, string Currency, DateOnly On, bool Cancelled)`; the 50 newest entries per currency are kept |
| Open credits | synchronous projection (`SyncProjectionByKeys`, keys from the item's state, ADR 0045) | `collections.open-credits/{company:D}:{customer:D}:{currency}` | `OpenCredits(IReadOnlyList<OpenCredit> Items)`, `OpenCredit(string DocumentNo, string Kind, decimal Amount)`: the customer's open payments and credit memos (positive) and open customer refunds (negative) in that currency, folded from Payments' open-item events |
| Reminder | event-sourced | `collections.reminder/{company:D}:{no}` | `ReminderState(ReminderSent Sent, ReminderCancelled? Cancelled)` |

A `documentNo` or `no` in a key is escaped as in the sales documents' and open items' stream keys. Terms used below:

- An invoice's **level** is the highest `Level` among its entries that are `Raised` and not `Cancelled`, or 0 when it
  has none.
- Its **last reminded on** is the latest `On` among those entries.
- A customer's **last reminder** in a currency is the latest `On` of its entries in that currency that are not
  cancelled.
- A stop or hold is **active** on a day `d` when it exists and its `Until` is null or `d ≤ Until`.

Only the module's commands write these records, and only the kernel writes the projection rows.
`record.restore-version` on any of the records is refused `collections.restore-not-allowed` (field `record`). Going
back is done with the commands themselves: set the settings or terms again, resume, release.

### Settings and terms

`ReminderSettings(bool Enabled, string DefaultTerms, IReadOnlyList<ReminderTerms> Terms, decimal MinimumAmount, int
CustomerMinDays, LateChargeSettings Charges)`, `ReminderTerms(string Code, [AgentVisible(TrustReasons.CompanyText)]
string Name, IReadOnlyList<ReminderLevel> Levels, decimal? ContractRatePercent = null)`, `ReminderLevel(int
DaysOverdue, int DaysAfterPrevious, int PayWithinDays, bool Charges)` (level n is the n-th entry),
`LateChargeSettings(bool Interest, bool Compensation)`. The terms name is free text a person writes for people: shown
in the app, never on a letter and never read by a rule.

**Built-in defaults** (`ReminderDefaults.Settings`), used while no record exists:
- `Enabled` false, `DefaultTerms` `STANDARD`;
- one terms, `STANDARD` "Standard", with levels (7, 0, 7, false), (21, 14, 7, true) and (35, 14, 7, true), no
  contract rate;
- `MinimumAmount` 5.00, `CustomerMinDays` 7;
- no interest and no compensation.

**Validation.** A broken rule is refused `collections.settings-invalid`, with the field path:
- 1 to 10 terms. Each code is 1–20 characters of `A-Z 0-9 -` and unique; each name is 1–100 characters without line
  breaks.
- 1 to 5 levels per terms. `DaysOverdue` is 0–365 and greater than the previous level's. `DaysAfterPrevious` is 0 for
  level 1 and 1–365 for the others. `PayWithinDays` is 1–60.
- A `ContractRatePercent`, when given, is above 0, at most 100, with at most 4 decimals.
- `DefaultTerms` names one of the terms.
- `MinimumAmount` is 0 to 1,000,000.00, with at most 2 decimals. `CustomerMinDays` is 0–90.
- The statutory slot is asked for a business obligor on the command's `On` (the company's date). With `Interest` on
  and any terms without a contract rate, it must give a rate for that day; with `Compensation` on, it must give a fee.
  Otherwise the refusal is `collections.statutory-not-available` (field `settings.charges.interest` or
  `settings.charges.compensation`).

### The rules (ADR 0041)

| Slot | Kind | Request → result | Built-in | Check (on results that did not come from the built-in) | Replaced from outside by |
| --- | --- | --- | --- | --- | --- |
| `collections.reminder-selection` | decision rule (company-bindable) | `ReminderSelectionRequest` → `ReminderSelectionResult` | section 3 | Each proposal: a customer of the request that is not stopped, in a currency of its overdue invoices, at most once; not when the customer's credits in that currency are at least the open amounts; channel `email` only when the customer's address is `ok`. Its lines: that customer's invoices of the request in that currency, due before `AsOf`, not held, each once; each at the invoice's level (listed) or one more (raised); a raised line at most the terms' last level; at least one line raised; the proposal's level is its highest raised level. Otherwise `kernel.rule-result-invalid` | `collections.send-reminder` with explicit lines, `source` and `externalRef`: an outside system that picks reminders itself submits the ordinary command, under the same policy |
| `collections.late-charges` | decision rule (company-bindable) | `LateChargesRequest` → `LateChargesResult` | decisions 9–11, section 4 | Lines only for invoices of the request; at most one interest charge and one fee each. Amounts 0 or more, at the currency's decimals. Periods inside the days after the due date through the reminder date; principal at most the invoice amount. No interest when the request's basis is `none`; no fee when the request's compensation is off. Nothing at all when the level shows no charges. Otherwise `kernel.rule-result-invalid` | Not by command: a claim's figures are never caller input |
| (refinement of `collections.late-charges` by `Localization.EE`) | statutory refinement: runs after any bound provider | the same | removes every fee when the request's customer is not a business obligor | — | — |
| `collections.statutory-late-charges` | statutory slot (not bindable) | `StatutoryLateChargesRequest` → `StatutoryLateCharges?` | null: the core knows no law | — | — (a localization answers; ADR 0041 decision 4) |
| `collections.delivery-facts` | provider slot (not a decision rule, not bindable) | `DeliveryFactsRequest` → `DeliveryFacts` | address `ok`, no phone | — | — (Documents answers it) |
| `numbering.series` (exists) | decision rule | new site `collections.reminder`, default series `RE` | the default series | as today | — |

**Selection.**
- `ReminderSelectionRequest(CompanyId Company, DateOnly AsOf, ReminderSettings Settings, IReadOnlyList<CustomerFacts>
  Customers) : IRuleRequest`, contract `collections.selection-request`.
  - `CustomerFacts(Guid CustomerId, ReminderTerms Terms, bool TermsMissing, bool Stopped, AddressStatus Address,
    IReadOnlyList<LastReminder> LastReminders, IReadOnlyList<InvoiceFacts> Invoices, IReadOnlyList<CreditFacts>
    Credits)`: the customers with an open sales invoice due before `AsOf`. `Terms` are the customer's own, or the
    default terms with `TermsMissing` when the customer's code is no longer in the settings. `AddressStatus { None, Ok,
    Invalid, Flagged }`: `None` when the customer has no e-mail, otherwise Documents' answer.
  - `InvoiceFacts(string DocumentNo, string Currency, DateOnly DueDate, decimal Remaining, bool Held, int Level,
    DateOnly? LastRemindedOn)`.
  - `CreditFacts(string DocumentNo, string Kind, string Currency, decimal Amount)`: positive for payments and credit
    memos, negative for customer refunds.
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
  BusinessObligor, InterestBasis Basis, decimal? ContractRatePercent, bool Compensation, StatutoryLateCharges?
  Statutory, IReadOnlyList<ChargeInvoice> Invoices) : IRuleRequest`, contract `collections.late-charges-request`, with
  `InterestBasis { None, Statutory, ContractRate }`. The gathering sets `Basis` to `none` and `Compensation` to false
  when the settings turn them off or when the customer has open credits in the currency (decision 9); otherwise
  `Basis` is `contract-rate` when the customer's terms carry a rate, else `statutory`.
  - `ChargeInvoice(string DocumentNo, DateOnly DueDate, decimal Amount, IReadOnlyList<SettlementFact> Settlements)`.
  - `SettlementFact(DateOnly Date, decimal Amount, bool FromStart)`: the invoice's parts of its settlements that were
    not unapplied, one per part, with positive amounts. `FromStart` marks the part a credit memo settled. A part a
    payment settled has the payment's own posting date as `Date`, and a written-off part the settlement's; both
    count from the day after `Date`.
- `LateChargesResult(IReadOnlyList<InterestCharge> Interest, IReadOnlyList<FeeCharge> Fees, IReadOnlyList<string>
  Problems)`, contract `collections.late-charges-result`.
  - `InterestCharge(string DocumentNo, IReadOnlyList<InterestPeriod> Periods, decimal Amount)`, with
    `InterestPeriod(DateOnly From, DateOnly To, decimal Principal, decimal AnnualPercent, int Days)`. `From` and `To`
    are the first and last day counted.
  - `FeeCharge(string DocumentNo, decimal Amount)`.
  - `Problems` holds codes: `statutory-rate-missing`, `fee-currency`.

**Statutory.**
- `StatutoryLateChargesRequest(CompanyId Company, string? Country, bool BusinessObligor, DateOnly From, DateOnly To)`,
  contract `collections.statutory-request`. `Country` is the country of the company's pack; `BusinessObligor` as in
  decision 11.
- `StatutoryLateCharges(IReadOnlyList<StatutoryRate> Rates, decimal? FeePerInvoice, string? FeeCurrency, DateOnly?
  RatesKnownUntil)`, with `StatutoryRate(DateOnly From, DateOnly To, decimal AnnualPercent)`: the periods it knows
  inside the span, dates inclusive. `RatesKnownUntil` is the last day it has a rate for, whatever the span; null when
  it has none.

**Delivery facts.** `DeliveryFactsRequest(CompanyId Company, Guid CustomerId)` → `DeliveryFacts(AddressStatus Address,
string? CompanyPhone)`. Documents answers `invalid` when its address check refuses the customer's e-mail, `flagged`
when the address is flagged after a bounce, otherwise `ok`, and the phone of the company's document profile.

### Commands

`[CompanyDate]` below stands for `[ServerFilled, ClockDate(ClockZone.Company)] DateOnly? On = null`: the company's date
(decision 17).

| Contract | Record | Who | Scope |
| --- | --- | --- | --- |
| `collections.set-settings` | `SetReminderSettings(CommandId, ReminderSettings Settings, [CompanyDate] On)`, `[RequiresReason]`, `IPersonCommitRule` | a person | `setup.admin` |
| `collections.set-customer-terms` | `SetCustomerReminderTerms(CommandId, Guid CustomerId, string? TermsCode)`, `[ConsequenceClass(ConsequenceClass.PaymentTerms)]`; null = the default terms | anyone | `collections.send` |
| `collections.stop-reminders` | `StopReminders(CommandId, Guid CustomerId, StopReason Reason, DateOnly? Until = null, [CompanyDate] On)`, `[RequiresReason]`, `[ConsequenceClass(ConsequenceClass.PaymentTerms)]` | anyone | `collections.send` |
| `collections.resume-reminders` | `ResumeReminders(CommandId, Guid CustomerId, [CompanyDate] On)`, `[ConsequenceClass(ConsequenceClass.PaymentTerms)]` | anyone | `collections.send` |
| `collections.hold-invoice` | `HoldInvoice(CommandId, string DocumentNo, HoldReason Reason, DateOnly? Until = null, [CompanyDate] On)`, `[RequiresReason]`, `[ConsequenceClass(ConsequenceClass.PaymentTerms)]` | anyone | `collections.send` |
| `collections.release-invoice` | `ReleaseInvoice(CommandId, string DocumentNo, [CompanyDate] On)`, `[ConsequenceClass(ConsequenceClass.PaymentTerms)]` | anyone | `collections.send` |
| `collections.send-reminder` | `SendReminder(CommandId, Guid CustomerId, string Currency, IReadOnlyList<ReminderLineInput> Lines, ReminderChannel Channel, string? Note = null, string? Source = null, string? ExternalRef = null, [CompanyDate] On)` with `ReminderLineInput(string DocumentNo, int Level)`; `[DefaultAutonomy(AutonomyLevel.SuggestOnly, Highest = AutonomyLevel.ApprovalRequired)]` | anyone; for agents and plugins (outside apps act as plugins) suggest-only, and at most approval required | `collections.send` |
| `collections.cancel-reminder` | `CancelReminder(CommandId, string No, CancelReason Reason, [CompanyDate] On)`, `[RequiresReason]`, `IPersonCommitRule` | a person | `collections.send` |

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
- **Release and resume need a hold or stop active on `On`** (`collections.not-held`, `collections.not-stopped`).
- **`collections.send-reminder`** checks what section 5 lists. `Source` is 1–64 characters of `a-z 0-9 . -`
  (`collections.source-invalid`); `ExternalRef` is 1–200 characters of `A-Z a-z 0-9 . _ : -`
  (`collections.external-ref-invalid`). Both are display-only (ADR 0041 decision 6).
- **Agents and schedules.** There is no scheduled input for `collections.send-reminder`, so a schedule cannot pick the
  day's reminders (increment M).

### Events

**`collections.reminder-sent`** (`ReminderSent`): `No, CustomerId, Customer, Currency, CurrencyDecimals, Level,
LevelCount, TermsCode, Date, PayBy, Channel, Recipient?, Lines, Credits, Charges, Totals, Note?, Source?, ExternalRef?`.
Its parts:
- `Customer`: the customer's `PartySnapshot` (Finance) as of sending;
- `ReminderLine(string DocumentNo, string? IssuedNo, DateOnly DocumentDate, DateOnly DueDate, int DaysOverdue, decimal
  Amount, decimal Settled, decimal Remaining, string? PaymentReference, int Level, bool Raised)`, the issued number
  from the posted invoice;
- `ReminderCredit(string DocumentNo, string Kind, decimal Amount)`: payments and credit memos positive, customer
  refunds negative;
- `ReminderCharges(InterestBasis Basis, IReadOnlyList<InterestCharge> Interest, IReadOnlyList<FeeCharge> Fees)`;
- `ReminderTotals(decimal Remaining, decimal Credits, decimal Interest, decimal Fees, decimal TotalDue)`, where
  `Credits` is the net credit (never below zero) and `TotalDue = Remaining − Credits + Interest + Fees`.

`Customer`, `Recipient` and `Note` are `[PersonalData("customer", nameof(CustomerId))]` with the master key
(decision 19); the note is also `[AgentVisible(TrustReasons.CompanyText)]`. `Recipient` is the customer's e-mail when
the channel is e-mail. `PayBy` is `Date` plus the level's `PayWithinDays`.

**`collections.reminder-cancelled`**: `ReminderCancelled(string No, DateOnly On, CancelReason Reason)`.

Holds, stops, terms and settings are versioned records: their history is their versions, with provenance.

### Reads

- **`collections.proposals`** is a module endpoint (one contract, with a generated MCP read tool).
  - Request: `ReminderProposalsRequest(DateOnly? AsOf, Guid? CustomerId, ReminderSettings? Settings)`. `asOf` defaults
    to the company's today and may be up to 90 days later. A past date, or one more than 90 days ahead, is refused
    `collections.as-of-invalid`. A later day gives a forecast; the page offers Send only for today.
  - Each proposal carries the `SendReminder` input that would send it, the figures the command would store (lines with
    issued numbers, credits, charges, totals, pay-by date, level count), the customer's name, the recipient and its
    warnings. When the customer version that last changed the e-mail was saved by an agent or a plugin (from
    `IRecordHistory`), the proposal warns `collections.recipient-changed` (arguments: the date and the actor kind).
  - Each not-proposed row carries its reason and `NextOn`; for `Stopped`, also the stop's reason and end.
  - Proposals are ordered by level descending, then total due descending, then customer id. The read writes nothing.
  - With unsaved `settings`, it shows what those settings would propose (the settings form's preview).
  - Over more than 2,000 overdue invoices, it answers `collections.too-many-invoices`; with `customerId` it is always
    within reach.
  - While the company claims statutory interest, the answer carries `collections.rate-table-stale` as a page-level
    warning when it applies (`collections.charges-status`).
- **`collections.charges-status`** (query, no filter): `ChargesStatus(bool StatutoryInterest, DateOnly?
  RatesKnownUntil, IReadOnlyList<Warning> Warnings)`. `StatutoryInterest` is true while the settings claim interest
  and some terms have no contract rate. It asks the statutory slot once, for the company's date, and reads nothing
  else. It warns `collections.rate-table-stale` (argument: `RatesKnownUntil`) when the slot answers for the company
  and the company's date is after `RatesKnownUntil`. The settings page shows that warning whenever it applies.
- **`collections.reminders`** is a query over list index `collections.reminder-list`. Columns: number, date, customer,
  currency, level, final, total due, channel, status (`sent`, `cancelled`). Filters: `customerId`, `status`, `from`,
  `to`. Newest first.
- **Record view `collections.reminder`** (key: the number): the reminder with its lines, credits, charges, totals and
  cancellation, the PDF's status (`GET /documents/payment-reminder/{no}`) and its e-mail messages (`email.list` for
  the document).
- **`collections.invoice-reminders`** (query, filter `documentNo`): the invoice's hold and reminder history. It is the
  related list "Reminders" on the sales invoice record, with the actions "Hold from reminders" and "Include in
  reminders again".
- **Customer record**: the related list "Payment reminders" (`collections.reminders` with `customerId`), and the
  customer's terms and stop with the actions "Set reminder terms", "Stop reminders" and "Resume reminders"
  (`docs/specs/ui-extensions.md`).
- **Queue**: `CollectionsQueueSource` (an `IQueueSource`). While reminders are on, it shows one item per company,
  "Payment reminders to send: N", when today's proposals are not empty; the item links to the page. It runs the
  selection, without charges and recipients, when the queue is read: one query of the company's overdue
  sales-invoice items on `payments.open-item-list`, then three reads per invoice (open item, hold, history) and three
  per customer (its collections record, customer history and open-credits row), so at most 6,000 reads for the
  invoices at the cap. Above 2,000 overdue invoices it reads nothing more and shows "Payment reminders: over 2,000
  overdue invoices", linking to the page, which then asks for a customer (RM31). While the company claims statutory
  interest and `collections.charges-status` warns `collections.rate-table-stale`, it also shows that warning as an
  item of its own, linking to the settings page.
- **Access**: everything above needs `collections.send`; the record view is also readable with `documents.read`, and
  `collections.charges-status` with `setup.admin`. The
  read models classify their text members as `docs/specs/agent-redaction.md` requires: customer names as the customer
  list does, the terms name and the note `[AgentVisible(TrustReasons.CompanyText)]`.

### Errors and warnings

| Code | Field | When | Suggests |
| --- | --- | --- | --- |
| `collections.disabled` | — | sending while `enabled` is false | `collections.set-settings` |
| `collections.settings-invalid` | `settings.…` | a settings rule above | — |
| `collections.statutory-not-available` | `settings.charges.interest` / `settings.charges.compensation` | the statutory slot does not answer for the company | `collections.set-settings` with a contract rate on every terms |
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
| `collections.level-invalid` | `lines[i].level` | rule `next-or-current` (neither the invoice's level nor one more; argument `level`) or `beyond-final` (one more, but above the terms' last level) | — |
| `collections.nothing-raised` | `lines` | no line raises a level | — |
| `collections.lines-invalid` | `lines`, `lines[i].documentNo` | rule `empty`, `too-many` (over 200) or `duplicate` | — |
| `collections.earlier-than-terms` (agents and plugins) | `lines[i].level` | the terms would not raise the line yet | — |
| `collections.reminded-recently` (agents and plugins) | `customerId` | the customer's gap has not passed | — |
| `collections.credits-cover` | `lines` | the customer's open credits in the currency are at least the open amounts | `settlement.apply-payment` |
| `collections.customer-email-missing` | `channel` | channel `email`, and the customer has no e-mail | `customer.update` |
| `email.address-invalid` (Documents' validator) | `channel` | the customer's address fails Documents' check | `customer.update` |
| `email.address-suppressed` (Documents' validator) | `channel` | the customer's address is flagged | `email.clear-address-flag` |
| `collections.note-invalid` | `note` | rule `characters`, `length`, `email`, `url`, `iban`, `amount` or `number` (section 5) | — |
| `collections.source-invalid` / `collections.external-ref-invalid` | `source` / `externalRef` | the shape above | — |
| `kernel.unknown-number-series` | — | the company has no series `RE` | `number-series.define` |
| `collections.reminder-not-found` / `collections.reminder-already-cancelled` | `no` | — | — |
| `collections.restore-not-allowed` | `record` | `record.restore-version` on a collections record | — |
| `collections.as-of-invalid` | `asOf` | proposals for a past day or more than 90 days ahead | — |
| `collections.too-many-invoices` | — | proposals over more than 2,000 overdue invoices | — |
| `kernel.rule-result-invalid` | — | a bound rule's result fails its slot's check | `rule-binding.set` |

**Warnings** (the command is accepted with them; kernel warnings carry no suggestion, so the text names the command to
run):
- `collections.earlier-than-terms` (persons only; `lines[i].level`; arguments: days overdue and days since the
  previous reminder, against the terms' values);
- `collections.reminded-recently` (persons only; argument: the last reminder's date);
- `collections.below-minimum` (arguments: the amount asked for and the minimum);
- `collections.terms-missing` (`customerId`: the customer's terms are gone, so the default terms were used);
- `collections.statutory-rate-missing` (argument: the first day without a rate);
- `collections.charges-left-out` (arguments: the open credits' numbers; the text says to apply them with
  `settlement.apply-payment` first);
- `collections.fee-currency` (argument: the fee's currency);
- on reads only: `collections.rate-table-stale` (argument: the last day the statutory rates are known), on
  `collections.charges-status`, the proposals and the queue (RM44a);
- on proposals only: `collections.no-email` and `collections.address-unusable` (rule `invalid` or `flagged`) for a
  proposal with channel `manual`; `collections.unapplied-credit` (arguments: the credits' numbers);
  `collections.recipient-changed`.

**E-mail failure codes** (on `email.failed`, section 9): `collections.reminder-cancelled` and
`collections.recipient-erased`, besides the e-mail module's own `email.address-suppressed`.

## 1. Settings and terms

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM1 | No settings record | Read the settings / `collections.proposals` | The built-in defaults, `enabled` false / proposals are computed anyway, as a preview |
| RM2 | — | Eva: `collections.set-settings` with the defaults and `enabled` true, reason "Start reminders" | Version 1; the change log names Eva and the reason |
| RM3 | — | The same by Juhan (no `setup.admin`) / by Bot / by Bot with `setup.admin` added to its token / by Eva without a reason | `auth.missing-scope` / `auth.missing-scope` (the scope check comes first) / `collections.person-only` / `kernel.reason-required` (`provenance.reason`); nothing saved |
| RM4 | — | Terms code `std 1` / two terms `STANDARD` / a terms name with a line break / 6 levels / level 2 at 7 days overdue (level 1 is at 7) / level 1 with days after previous 3 / level 2 with days after previous 0 / days to pay 0 / default terms `GENTLE` not defined / minimum −1 / minimum 1.005 / gap 91 days | `collections.settings-invalid` with `settings.terms[0].code` / `settings.terms[1].code` / `settings.terms[0].name` / `settings.terms[0].levels` / `settings.terms[0].levels[1].daysOverdue` / `settings.terms[0].levels[0].daysAfterPrevious` / `settings.terms[0].levels[1].daysAfterPrevious` / `settings.terms[0].levels[0].payWithinDays` / `settings.defaultTerms` / `settings.minimumAmount` / the same / `settings.customerMinDays` |
| RM5 | — | Terms with a contract rate of 0 / 100.5 / 12.12345 / 12.1234 | `collections.settings-invalid` (`settings.terms[0].contractRatePercent`) in the first three cases / accepted |
| RM6 | Company B (no localization) | Interest on / compensation on / interest on with a contract rate on every terms | `collections.statutory-not-available` (`settings.charges.interest` / `settings.charges.compensation`) / accepted: every customer has a contract rate |
| RM7 | Settings version 1 | `record.restore-version` of the settings | `collections.restore-not-allowed` (`record`); going back is `collections.set-settings` again |

## 2. Customer terms, stops and holds

For this section and the next, the settings also hold terms `GENTLE` "Key accounts", with levels (14, 0, 14, false)
and (30, 21, 14, false), and `SHORT` "Short", with levels (7, 0, 7, false) and (21, 14, 7, true).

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
| RM17 | An e-mail (source kind `email`) in the provenance | Bot: `collections.hold-invoice` SI-140, `payment-promised` / `collections.release-invoice` SI-111 / `collections.stop-reminders` T / `collections.resume-reminders` L / `collections.set-customer-terms` T, `GENTLE` | Each waits for approval (consequence class `payment-terms`, policy-engine decision 7 (b)): `approval.requested`, and nothing changes until a person approves. Without a document source, and with no policy record, each runs |

## 3. Proposals (the built-in rule)

For each customer of the request, and each currency of its overdue invoices:

1. A stop active on `asOf` gives `Stopped`.
2. The candidates are its invoices in that currency with no hold active on `asOf`. With none, the result is `AllHeld`.
3. A candidate is **due** when its level is below the terms' last level and, for the next level (its level + 1):
   `asOf − due date ≥ DaysOverdue`, and either it was never reminded or `asOf − last reminded on ≥
   DaysAfterPrevious`. A candidate at or above the terms' last level is never due.
4. If no candidate is due, the result is `FinalLevelReached` when every candidate is at or above the last level.
   Otherwise it is `NotYetDue`, with `NextOn` the first day a reminder would be proposed if nothing changes: the
   earliest day a candidate becomes due (the later of due date + `DaysOverdue` and last reminded on +
   `DaysAfterPrevious`), but not before the customer's gap ends.
5. If the last reminder in that currency was fewer than `CustomerMinDays` days before `asOf`, the result is
   `RemindedRecently`, with `NextOn` = that date + `CustomerMinDays`.
6. Let open = the sum of the candidates' remaining amounts, and credits = the customer's open credits in that currency
   (net, never below zero). Credits ≥ open gives `CreditsCover`; open − credits < `MinimumAmount` gives
   `BelowMinimum`.
7. Otherwise there is a proposal:
   - every candidate is a line, ordered by due date, then number;
   - a due line goes to its level + 1 and is raised; any other line stays at its level, not raised, even above the
     terms' last level;
   - the proposal's level is the highest raised level;
   - the channel is `email` when the customer's address is `ok`, otherwise `manual` (warning `collections.no-email`
     or `collections.address-unusable`).

Charges are off in this section.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM18 | Test data, 14 Dec | `collections.proposals` | In order: **K**, level 3 of 3 (final): SI-101 (due 31 Oct, 44 days overdue, 1,200.00, settled 500.00, open 700.00, level 2 → 3) and SI-102 (issued no. 2026/457, due 30 Nov, 14 days, 300.00, open 300.00, 0 → 1); total due 1,000.00, pay by 21 Dec, e-mail. **S**, level 2: SI-130 (43 days, 89.00, 1 → 2); 89.00. **T**, level 1: SI-110 (8 days, 2,000.00, 0 → 1); 2,000.00; SI-111 is held and not listed. **U**, level 1: SI-140 (19 days, 640.00, 0 → 1), channel `manual`, warning `collections.no-email`. **P**, level 1: SI-150 (24 days, 600.00, 0 → 1), credit PR-9 450.00, total due 150.00, warning `collections.unapplied-credit` (PR-9). Not proposed: **L**, `Stopped` (payment plan, since 2 Dec). SI-103 (due 20 Dec) is on no reminder |
| RM19 | Test data, 4 Dec | Proposals for K | Not proposed, `NotYetDue`, next 7 Dec: SI-101 reaches level 3 on 7 Dec (31 Oct + 35 = 5 Dec; RE-2 on 23 Nov + 14 = 7 Dec), and SI-102 reaches level 1 on 7 Dec (30 Nov + 7) |
| RM20 | T reminded with RE-5 on 14 Dec (RM47); SI-111 released on 15 Dec | Proposals for T on 17 Dec / on 21 Dec | `RemindedRecently`, next 21 Dec / level 1: SI-110 (15 days, level 1, not raised: level 2 needs 21 days overdue and 14 after RE-5, so 28 Dec) and SI-111 (20 days, 0 → 1); total due 2,800.00 |
| RM21 | K reminded with RE-4 on 14 Dec (RM45: SI-101 at 3, SI-102 at 1) | Proposals for K on 28 Dec | Level 2: SI-101 (58 days, level 3, not raised: final), SI-102 (28 days, 1 → 2: 21 days overdue from 21 Dec, 14 days after RE-4 on 28 Dec), SI-103 (8 days, 0 → 1); total due 1,450.00 |
| RM22 | RM21, and SI-102 and SI-103 paid in full on 22 Dec | Proposals for K on 28 Dec | `FinalLevelReached`: SI-101 had its final reminder (RE-4) |
| RM22a | RM21's Given; on 20 Dec Eva sets K's terms to `SHORT` | Proposals for K on 28 Dec; Eva sends the proposal | Level 2 of 2 (final): SI-101 listed at level 3 (above `SHORT`'s last level, kept as it is), SI-102 1 → 2, SI-103 0 → 1; total due 1,450.00. Sending it is accepted. The changed terms do not block the customer's reminders |
| RM23 | Juhan on 14 Dec: hold SI-140, `payment-promised`, until 18 Dec | Proposals for U from 14 to 18 Dec / on 19 Dec | `AllHeld` / level 1, SI-140 (24 days) |
| RM24 | PR-9 is 600.00 / 596.00 | Proposals for P | `CreditsCover` / `BelowMinimum` (600.00 − 596.00 = 4.00, below 5.00) |
| RM24a | A customer refund PM-3 of 100.00 paid to P on 11 Dec, not applied | Proposals for P | Credits PR-9 450.00 and PM-3 −100.00 (net 350.00); total due 250.00; warning `collections.unapplied-credit` (PR-9, PM-3) |
| RM25 | RM8 (T on `GENTLE`) | Proposals for T on 14 Dec / on 20 Dec | `NotYetDue`, next 20 Dec (6 Dec + 14) / level 1 with SI-110, pay by 3 Jan 2027 (14 days to pay) |
| RM26 | RM8, then the settings saved without `GENTLE` | Proposals for T on 14 Dec | The default terms: level 1 with SI-110, warning `collections.terms-missing` |
| RM26a | Bot changed T's e-mail to `pay@tamm.example` with `customer.update` on 12 Dec | Proposals for T on 14 Dec | Recipient `pay@tamm.example`, with the warning `collections.recipient-changed` (12 Dec, agent). After Eva sets the address again, the warning is gone |
| RM27 | K also owes SI-105, USD 1,000.00, due 20 Nov | Proposals for K on 14 Dec | Two proposals, EUR (as RM18) and USD (level 1, SI-105, 24 days); the gap and the minimum count per currency |
| RM28 | — | Eva: proposals with unsaved settings, `minimumAmount` 200.00 | S (89.00) and P (150.00) are `BelowMinimum`; K, T and U are proposed as in RM18; nothing saved |
| RM29 | — | On 14 Dec: proposals for 13 Dec / for 15 Mar 2027 (91 days ahead) | `collections.as-of-invalid` (`asOf`) both |
| RM30 | — | On 14 Dec: proposals for 21 Dec | A forecast: days overdue, levels and charges as of 21 Dec, from today's open amounts, holds and stops (a hold or stop counts when it is active on 21 Dec). SI-103 (due 20 Dec) joins K's lines at level 0, not raised: it reaches level 1 on 27 Dec |
| RM31 | 2,001 overdue invoices | Proposals / with `customerId` K | `collections.too-many-invoices` / K's proposal |
| RM32 | A bound provider `acme.selection` (`rule-binding.set`) that proposes SI-111 (held) / SI-110 at level 2 / two EUR proposals for K / P although its credits cover it / U by `email` / SI-103 (not yet due) | Proposals | `kernel.rule-result-invalid` in each case; nothing else changes |
| RM33 | T blocked (`customer.update` with `blocked` true) | Proposals for T on 14 Dec | As in RM18: blocking stops new invoices, not reminders |

## 4. Late charges

In this section the settings claim interest and the compensation, and `test-statutory` answers. Terms `CONTRACT12`
"Contract rate" have the standard levels and a contract rate of 12.0000 %.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM34 | 14 Dec | Proposals for K (level 3, which shows charges) | Interest on SI-101: periods 1–20 Nov on 1,200.00 at 10.00 % (20 days) and 21 Nov–14 Dec on 700.00 (24 days); (1,200.00 × 20 + 700.00 × 24) × 10 % / 365 = 11.178 → **11.18**. SI-102: 300.00 × 14 days (1–14 Dec) × 10 % / 365 = **1.15**. Compensation 40.00 for each invoice. Totals: open 1,000.00, credits 0.00, interest 12.33, fees 80.00, **total due 1,092.33** |
| RM35 | 14 Dec | Proposals for S (level 2) | Interest on SI-130: 89.00 × 43 days (2 Nov–14 Dec) × 10 % / 365 = **1.05**. No compensation: S is a natural person (VÕS § 113¹ (4)). Total due 90.05 |
| RM35a | — | The rules for a customer with a registration number and `NaturalPerson` true (a sole trader) / with neither number and `NaturalPerson` false / with a registration number and `NaturalPerson` not set | No fee / a fee of 40.00 / a fee of 40.00: the fee follows the natural-person rule of `CustomerPersonalData` |
| RM36 | 14 Dec | Proposals for T (level 1) | No charges: level 1 shows none |
| RM37 | SI-102 unpaid | The rule for SI-102 alone on 15 Jan 2027 | Periods 1–31 Dec 2026 on 300.00 at 10.00 % (31 days) and 1–15 Jan 2027 at 9.50 % (15 days); (300 × 31 × 10 + 300 × 15 × 9.5) / 100 / 365 = **3.72** |
| RM37a | — | The rule for an invoice of 1,000.00 due 15 Feb 2028, on terms with a contract rate of 12.00 %, on 15 Mar 2028 | 29 days (16 Feb–15 Mar 2028, 29 Feb counted), each 1/365 of the rate: 1,000.00 × 29 × 12 % / 365 = **9.53** |
| RM38 | `test-statutory` without a rate for 2027 | K's charges on 15 Jan 2027 | No interest on any line, and the warning `collections.statutory-rate-missing` (from 1 Jan 2027); the compensation stays |
| RM39 | K on `CONTRACT12` | Proposals for K on 14 Dec | Interest at 12.00 %, basis `contract-rate`: SI-101 13.41 and SI-102 1.38 (14.79 together); the compensation as in RM34; total due 1,094.79. Customers on other terms keep the statutory rate |
| RM40 | Credit memo SC-4 for 100.00 applied to SI-102 on 10 Dec | K's charges on 14 Dec | The SI-102 line shows 300.00, settled 100.00, open 200.00; interest 200.00 × 14 × 10 % / 365 = **0.77** (a credit memo counts from the start) |
| RM40a | Payment PR-8 of 200.00 applied to SI-102 on 10 Dec, with 10.00 written off in the same settlement | K's charges on 14 Dec | SI-102 open 90.00; interest (300.00 × 10 days, 1–10 Dec, + 90.00 × 4 days, 11–14 Dec) × 10 % / 365 = **0.92**: PR-8 (posted 10 Dec) and the part written off (in the settlement of 10 Dec) count from the next day |
| RM41 | PR-7's application to SI-101 unapplied on 12 Dec | K's proposal on 14 Dec | SI-101 open 1,200.00; credit PR-7 500.00; no interest and no fees, with the warning `collections.charges-left-out` (PR-7): New Day does not decide which invoice PR-7 pays. Total due 1,000.00. Once PR-7 is applied again, whatever the settlement's date, RM34's charges return: a payment counts from the day after its own posting date (20 Nov) |
| RM41a | RM47 (RE-8 to P on 14 Dec); PR-9 still not applied | Proposals for P on 28 Dec | Level 2 (38 days overdue; 14 days after RE-8), which shows charges: no interest and no fee, warning `collections.charges-left-out` (PR-9); total due 150.00 |
| RM42 | Interest and compensation off | Proposals | No charges anywhere; the letters show none |
| RM42a | — | The rule for a USD reminder at a level that shows charges, for a business obligor | Interest in USD at the statutory rate; no fee, with the warning `collections.fee-currency` (EUR) |
| RM43 | A bound `acme.charges` that returns interest for SI-999 / −1.00 / 0.123 / a fee while the compensation is off / interest while the basis is `none` (RM41) / a 40.00 fee for S | K's proposals / RM41's / S's | `kernel.rule-result-invalid` in the first five cases / S's reminder has no fee: the Estonian statutory refinement, which runs after the bound provider, removes it |
| RM44 | `Localization.EE` installed | Ask `collections.statutory-late-charges`, for a fixed date: the first day of the latest half-year the table covers. For an Estonian-pack company: a business obligor / a consumer. For a company with another pack | That half-year's § 94 rate plus 8.00 points, `RatesKnownUntil` its last day, and a fee of 40.00 EUR / the same without a fee / null. The test is deterministic: it never uses the calendar date, so it gives the same result on any day. Each table row cites its Eesti Pank notice in a code comment, and the test pins the rows as published. The pack also registers RM43's refinement |
| RM44a | Interest on; `test-statutory` (rates known until 30 Jun 2027) | On 1 Jul 2027: read `collections.charges-status`, the queue and K's proposal / the same on 30 Jun 2027 / on 1 Jul 2027 with interest off | `collections.rate-table-stale` (30 Jun 2027) on the status, as a queue item and as the proposals' page-level warning; K's proposal claims no interest, with `collections.statutory-rate-missing` (from 1 Jul 2027), exactly as for missing rates / no warning / the status still warns, so the settings page shows it; the queue and the proposals do not |

## 5. Sending

Validators run before the handler, so for channel `email` Documents' e-mail validator refuses first when the customer's
address fails its check or is flagged (`email.address-invalid`, `email.address-suppressed`, field `channel`). The
handler then checks, in this order, and refuses with the first failing check; within one check, every line is checked:

1. Reminders are on (`collections.disabled`).
2. The customer exists (`customer.not-found`) and has no stop active on `On` (`collections.customer-stopped`).
3. The lines:
   - 1 to 200 lines, with no number twice (`collections.lines-invalid`);
   - each is an open `sales-invoice` item (`collections.invoice-not-found`, `collections.invoice-closed`);
   - of this customer and this currency (`collections.invoice-not-of-customer`);
   - due before `On` (`collections.invoice-not-overdue`);
   - with no hold active on `On` (`collections.invoice-held`);
   - at the invoice's level or one more, and a raised line at most the terms' last level (`collections.level-invalid`);
   - at least one line is raised (`collections.nothing-raised`).
4. For an agent or a plugin: the terms would raise every raised line on `On` (`collections.earlier-than-terms`), and
   the customer's gap has passed (`collections.reminded-recently`).
5. The customer's open credits in the currency (its open-credits row) are below the open amounts
   (`collections.credits-cover`).
6. For channel `email`: the customer has an e-mail address (`collections.customer-email-missing`).
7. The number is drawn: `numbering.series` site `collections.reminder`, default `RE` (`kernel.unknown-number-series`
   when the company has no such series).
8. When the reminder's level shows charges, the rules are asked: the statutory slot (when the basis is `statutory` or
   the compensation is on), then `collections.late-charges`.
9. The note passes the validator below.
10. It emits `collections.reminder-sent` on the reminder's stream and appends the invoice and customer history entries.
    Documents' contributors add the issue snapshot and, for e-mail, the waiting message (section 9).

For a person, the warnings are `collections.earlier-than-terms` for each raised line the terms would not raise yet,
`collections.reminded-recently`, `collections.below-minimum`, `collections.terms-missing`,
`collections.statutory-rate-missing`, `collections.charges-left-out` and `collections.fee-currency`; an agent or plugin
gets the same ones except the first two, which refuse it.

For an agent or a plugin the policy decides around these checks, as it does today: under suggest-only the result is
`policy.suggest-only` whatever the checks say, with the checked plan in `Policy.Proposal`; under approval required, a
plan the checks refuse gets their refusal, and no approval is stored (policy-engine decision 5).

**The note validator** is deterministic. It works on a copy of the note and refuses `collections.note-invalid` with
the first rule that matches, the matched text as argument:

1. Normalise to Unicode NFKC, so fullwidth digits and signs become plain ones.
2. `characters`: a control character other than a line feed, or a character of category Cf (format, such as zero-width
   spaces and direction marks), Co (private use) or Cs (surrogate).
3. `length`: more than 600 characters after trimming, or more than 10 lines.
4. Mask the reminder's own values (case ignored) where each stands alone, with no letter or digit directly before or
   after it, replacing each with a mark that holds no letter, digit, `@` or dot:
   - its amounts (each line's amount, settled and open amount; each credit; each interest charge and fee; the
     totals), written in the English (`1,092.33`) or Estonian (`1 092,33`, with any space) format, or without grouping
     (`1092.33`, `1092,33`);
   - its numbers: the reminder's number, each line's number and issued number, each credit's number; the reminder's
     level and level count, each line's days overdue and the days to pay;
   - each line's payment reference;
   - its dates (the reminder date, the pay-by date, each line's document and due date) in ISO (`2026-12-21`),
     Estonian (`21.12.2026`) or English (`21 Dec 2026`) format;
   - the company's registry code, and the phone of its document profile (`collections.delivery-facts`), with or
     without its country code and spaces.
5. Remove every separator (Unicode category Z, which includes no-break and thin spaces) and every line feed, then:
   - `email`: an `@`;
   - `url`: `://`, `www.`, or a dot followed by a top-level domain and then a non-letter or the end, anywhere in a
     word, case ignored; the domains are IANA's root zone list and the reserved `example`, `test`, `invalid` and
     `localhost`;
   - `iban`: two letters, two digits, then 11–30 letters or digits;
   - `amount`: a digit left in a number with two decimals;
   - `number`: any other digit left.

So a note can repeat the reminder's own figures, numbers, references and dates, and the company's phone and registry
code, but no other number, no address and no link. Because separators are removed, a sentence break that forms a
domain, such as "paid. Info", is refused as `url`: a false refusal accepted on purpose, which the person rephrases.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM45 | RM18 | Eva on 14 Dec: `collections.send-reminder` K, EUR, [SI-101 level 3, SI-102 level 1], `email` | `collections.reminder-sent` on `collections.reminder/A:RE-4`: no. RE-4, date 14 Dec 2026, K's party snapshot (Kask OÜ, 10000001, record version 1), level 3 of 3, terms `STANDARD`, pay by 21 Dec 2026, `email` to `arved@kask.example`, the two lines of RM18 (document dates 17 Oct and 16 Nov; SI-102 with issued no. `2026/457`; each invoice's payment reference), no credits, charges basis `none`, totals 1,000.00 / 0.00 / 0.00 / 0.00 / 1,000.00. Invoice history: SI-101 gains (RE-4, 14 Dec, 3, raised) and SI-102 (RE-4, 14 Dec, 1, raised); K's customer history gains (RE-4, EUR, 14 Dec). Documents adds the issue snapshot and a waiting e-mail message (RM83). No journal lines. Simulated first: the same events with the number previewed as RE-4 and not drawn, and nothing written; no render or e-mail follows a simulation |
| RM45a | 13 Dec 2026, 23:30 UTC (01:30 on 14 Dec in Tallinn) | Eva opens the page and sends K's proposal | The page's proposals are for 14 Dec, and the reminder is RM45's: dated 14 Dec 2026, with the same lines and figures |
| RM46 | RM45 | The same command (same id) / a new id with the same content / a new id with SI-101 at 4 | A duplicate: nothing new / `collections.nothing-raised` (`lines`): SI-101 is at level 3 and SI-102 at 1 now / `collections.level-invalid` (`lines[0].level`, rule `beyond-final`) |
| RM47 | RM45 | Juhan sends T [SI-110 level 1], S [SI-130 level 2], U [SI-140 level 1] `manual` and P [SI-150 level 1], one plan each | RE-5, RE-6, RE-7, RE-8. U's reminder has no recipient and no e-mail message. P's has credit PR-9 450.00 and total due 150.00 |
| RM48 | RM18 | Send T [SI-110 at 2] / T [SI-110 at 1, SI-111 at 1] / K [SI-101 at 3, SI-103 at 1] / K [SI-110 at 1] / K in USD with SI-101 / K [SI-999 at 1] / K [SI-101 at 4] / K [SI-101 at 2, SI-102 at 0] | `collections.level-invalid` (`lines[0].level`, rule `next-or-current`) / `collections.invoice-held` (`lines[1].documentNo`) / `collections.invoice-not-overdue` (`lines[1].documentNo`) / `collections.invoice-not-of-customer` (`lines[0].documentNo`, rule `customer`) / the same with rule `currency` / `collections.invoice-not-found` / `collections.level-invalid` (rule `next-or-current`: SI-101 is at level 2) / `collections.nothing-raised` (`lines`) |
| RM49 | RM11 (L stopped) | Send L [SI-120 at 1] | `collections.customer-stopped` (`customerId`), suggesting `collections.resume-reminders` |
| RM50 | — | Send U [SI-140 at 1] by `email` / by `manual` | `collections.customer-email-missing` (`channel`), suggesting `customer.update` / accepted |
| RM51 | K's address flagged after a hard bounce | Proposals / send K's proposal by `email` / by `manual` | K's proposal is `manual`, with the warning `collections.address-unusable` (rule `flagged`) / `email.address-suppressed` (`channel`), suggesting `email.clear-address-flag` / accepted |
| RM52 | PR-9 is 600.00 / 596.00 | Send P [SI-150 at 1] | `collections.credits-cover` (`lines`), suggesting `settlement.apply-payment` / accepted, total due 4.00, with the warning `collections.below-minimum` (4.00, 5.00) |
| RM53 | 10 Dec; the rule (agent, `collections.send-reminder`, approval-required) | Eva sends T [SI-110 at 1] (4 days overdue) / Bot submits the same | Accepted, with the warning `collections.earlier-than-terms` (`lines[0].level`: 4 days overdue, the terms say 7) / refused `collections.earlier-than-terms` (`lines[0].level`), and no approval is stored: agents follow the terms. Without the rule, Bot gets `policy.suggest-only` first |
| RM54 | RM47 (RE-5 to T on 14 Dec); SI-111 released on 15 Dec; the rule (plugin, `collections.send-reminder`, approval-required) | On 17 Dec, Eva sends T [SI-110 at 1, SI-111 at 1] / Acme Collect submits the same | Accepted, with the warning `collections.reminded-recently` (last 14 Dec, gap 7 days) / refused `collections.reminded-recently` (`customerId`), and no approval is stored |
| RM55 | — | 201 lines / SI-101 twice / no lines | `collections.lines-invalid` (`lines`, rule `too-many`) / (`lines[1].documentNo`, rule `duplicate`) / (`lines`, rule `empty`) |
| RM56 | RM18 | K's proposal with the note "Maksa EE12 3456 7890 1234 5678" / the same IBAN with no-break (U+00A0) or thin spaces (U+2009) between the groups / the same with a zero-width space (U+200B) inside / a right-to-left override (U+202E) / a private-use character (U+E000) / "Pay at https://pay.example/k" / "pay.example/k" / "pay . example" / "Kirjutage eva＠demo.example" (fullwidth ＠) / "Helistage ５５５ ０１９９" (fullwidth digits) / "Total 999.00 EUR" / "Total 999 EUR" / "Server 10.0.0.1" / "We have not been paid. Info: see below" / 601 characters / 11 lines | `collections.note-invalid` (`note`), rules `iban` / `iban` / `characters` / `characters` / `characters` / `url` / `url` / `url` / `email` / `number` / `amount` / `number` / `number` / `url` (the accepted false refusal) / `length` / `length` |
| RM57 | Charges on (section 4) | K's reminder with the note "Kokku 1 092,33 EUR (arve 2026/457), viitenumber {SI-101's payment reference}, tasuda hiljemalt 2026-12-21. Küsimuste korral +372 0000 0000, registrikood 12345678." | Accepted: every number in it is the reminder's own or the company's |
| RM58 | `enabled` false | Send K's proposal | `collections.disabled`; proposals still answer |
| RM59 | A company without series `RE` | Send | `kernel.unknown-number-series`, suggesting `number-series.define` |
| RM60 | The rule (plugin, `collections.send-reminder`, auto-run-silent) / no policy record | Acme Collect sends K's proposal with `source` `acme-collect` and `externalRef` `run-77` | `approval.requested`: the rule is capped at approval required (decision 14); when Eva approves, it commits with the same checks and figures as a person's, and the reminder shows the source / refused `policy.suggest-only` (rule `command-default`) |
| RM61 | — | `source` "Acme Collect" / `externalRef` with a line break, or 201 characters long | `collections.source-invalid` (`source`) / `collections.external-ref-invalid` (`externalRef`) |
| RM62 | RM18 | Eva and Juhan send K's proposal at the same moment | One commits as RE-4. The other read the histories the first changed, so it conflicts and is decided again after the first: refused `collections.nothing-raised` |
| RM62a | RM18 | Juhan sends P's proposal [SI-150 at 1] while Eva records P's payment PR-11 of 150.00 (`payment.record-received`, not applied), which commits first | Juhan's send read P's open-credits row, which PR-11 changed, so it is decided again: PR-9 450.00 and PR-11 150.00 cover SI-150's 600.00, refused `collections.credits-cover` |
| RM63 | Charges on (RM34) | Send K's proposal | The reminder stores RM34's figures: interest charges with their periods, fees 40.00 and 40.00, totals 1,000.00 / 0.00 / 12.33 / 80.00 / 1,092.33, basis `statutory` |
| RM64 | A 300.00 payment applied to SI-102 after the page loaded | Eva sends the proposal as loaded | `collections.invoice-closed` (`lines[1].documentNo`); read again, K's proposal holds SI-101 only |

## 6. Cancelling

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM65 | RM45, and RE-4 e-mailed (RM84) | Eva on 15 Dec: `collections.cancel-reminder` RE-4, `sent-in-error`, reason "Customer had paid in cash on 12 Dec" | `collections.reminder-cancelled` on `collections.reminder/A:RE-4` (15 Dec, `sent-in-error`). The RE-4 entries of SI-101 and SI-102 are marked cancelled, so their levels are 2 and 0 again and K's last reminder is 23 Nov. The PDF and the sent e-mail stay. The reminders list shows RE-4 as cancelled |
| RM66 | RM65 | Proposals for K on 15 Dec | K at level 3 again, as RM18 (45 and 15 days overdue) |
| RM67 | RM65; RE-5 sent (RM47) | Cancel RE-4 again / RE-99 / Bot cancels RE-5 / RE-5 without a reason | `collections.reminder-already-cancelled` (`no`) / `collections.reminder-not-found` (`no`) / `collections.person-only` / `kernel.reason-required` |
| RM68 | RE-1 (level 1) and RE-2 (level 2) for SI-101 | Cancel RE-1 | SI-101 stays at level 2, because RE-2 raised it; nothing else changes |
| RM69 | RM47 (RE-7 to U, `manual`) | Juhan cancels RE-7, `paid-before` | Cancelled; there was no e-mail; SI-140 is back at level 0 and U's last reminder is gone, so U is proposed again at level 1 |

## 7. Agents and policy; the company's date

The kernel gains two things in increment E.

**`[DefaultAutonomy(AutonomyLevel level, Highest = ...)]`** on a command type (a change to
`docs/specs/slice-4/policy-engine.md`). For an agent or plugin step:
- A policy rule that names the command exactly decides the level, but never a more permissive one than `Highest`
  when it is set.
- Otherwise the level is the more restrictive of the matching rule's level and the default; with no matching rule it
  is the default.
- The check runs even when the company has no policy record; today a plan without a record and without a consequence
  class skips policy entirely (`PlanPolicy`).
- When the default or the ceiling decided, the decision records the rule as `command-default`.
- Only `SuggestOnly` and `ApprovalRequired` are allowed as a default or a ceiling; a module that declares anything else
  stops the host at startup (`kernel.default-autonomy-invalid`).
- People and the system are not affected.

The default is a floor that only a rule naming the command can lift. A company's broad rule written before reminders
existed, such as (agent, `*`, auto-run-silent), therefore never lets an agent send claims to customers. For
`collections.send-reminder` the ceiling is approval required in release 1 (question 1).

**`[ClockDate(ClockZone.Company)]`**, a variant of `[ClockDate]` (a change to `docs/specs/slice-4/personal-data.md`,
PD23): the kernel sets the member to the company's date in its time zone, as `CompanyTime.Today` gives it to reads (a
company without a zone gets the UTC date). Plain `[ClockDate]` stays UTC.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM70 | No policy record | Bot submits K's proposal | Refused `policy.suggest-only` (rule `command-default`, argument `collections.send-reminder`); nothing written and RE-4 not drawn. `Policy.Proposal` holds the reminder as simulated (number previewed as RE-4) |
| RM71 | Rule (agent, `collections.send-reminder`, approval-required) | Bot submits it on 14 Dec, and Eva approves on 15 Dec | `approval.requested` with the proposal. On approval it commits as Bot's command with Eva as approver, dated 15 Dec (the approval day, with figures as of 15 Dec), and RE-4 is drawn then |
| RM72 | Rule (agent, `collections.send-reminder`, auto-run-with-notice) / only (agent, `*`, auto-run-silent) | Bot submits it | `approval.requested`: the rule is capped at approval required (rule `command-default`) / refused `policy.suggest-only` (rule `command-default`) |
| RM73 | Rule (person, `collections.send-reminder`, approval-required) | Juhan sends T's proposal; Juhan approves it himself / Eva approves | `approval.self-approval` / it commits (four-eyes, the existing engine) |
| RM74 | A test command `pay-test.remind` with `[DefaultAutonomy(SuggestOnly, Highest = ApprovalRequired)]`, and no policy record / the rule (agent, `pay-test.*`, approval-required) / the rule (agent, `pay-test.remind`, auto-run-silent) / the rule (agent, `pay-test.remind`, approval-required) / no policy record; and a test module that declares `[DefaultAutonomy(AutoRunSilent)]` | Bot runs it, in the first four cases / a person runs it / the host starts | Refused `policy.suggest-only` (rule `command-default`) / the same: the default is stricter than a rule that does not name the command / approval required (rule `command-default`: the ceiling) / approval required (the rule's own code) / it runs, with `Policy` null / the host does not start: `kernel.default-autonomy-invalid` |
| RM74a | 13 Dec 2026, 23:30 UTC | A test command with `[ServerFilled, ClockDate(ClockZone.Company)] On`, in company A (Europe/Tallinn) / in company B (no time zone); a plain `[ClockDate]` member | 14 Dec 2026 / 13 Dec 2026 / 13 Dec 2026 |

## 8. The reminder document (Documents)

Documents gains:
- the document type `payment-reminder` in `DocumentTypes.All`, found by type and number like the sales types;
- its data contract `PaymentReminderDocument` (contract version 1.0.0; root `document`) with:
  - `number`, `date`, `pay_by`, `level`, `level_count`, `final`, `currency`, `currency_decimals`;
  - `company` (the `DocumentCompany` of the issue snapshot) and `customer` (from the reminder's own sealed party
    snapshot, decision 19);
  - `lines[]` (`document_no`, `issued_no`, `document_date`, `due_date`, `days_overdue`, `amount`, `settled`,
    `remaining`, `payment_reference`, `level`, `raised`) and `credits[]` (`document_no`, `kind`, `amount`);
  - `interest[]` (`document_no`, `amount`, `periods[]` with `from`, `to`, `principal`, `annual_percent`, `days`),
    `fees[]` (`document_no`, `amount`), `interest_basis` and `totals` (`remaining`, `credits`, `interest`, `fees`,
    `total_due`);
  - `note`;
- a contributor on `collections.send-reminder` that writes `documents.document-issued` with the seller as issued and
  no tax categories, as `docs/specs/documents-as-posted.md` does for invoices; the buyer is the reminder's snapshot;
- the render trigger `collections.reminder-sent`;
- a retention class `correspondence` (`RetentionClasses`) for rendered reminders, which are letters, not source
  documents;
- neutral English and Estonian system templates, plus an Estonian country template in `Localization.EE` that names the
  law. The invoice column shows a line's issued number when it has one, otherwise its number.

The wording per level:

| Level | en | et |
| --- | --- | --- |
| 1 (not final) | "Payment reminder. Our records show the invoices below as unpaid. If you have already paid, please disregard this reminder." | "Maksemeeldetuletus. Meie andmetel on allolevad arved tasumata. Kui olete juba tasunud, palume seda meeldetuletust mitte arvestada." |
| Later, not final | "Further payment reminder. The invoices below are still unpaid. Please pay the total due by {pay by}." | "Korduv maksemeeldetuletus. Allolevad arved on endiselt tasumata. Palume tasuda kogusumma hiljemalt {pay by}." |
| Final | "Final payment reminder. Please pay the total due by {pay by}. If we do not receive payment by then, we may take further steps to collect the debt." | "Viimane maksemeeldetuletus. Palume tasuda kogusumma hiljemalt {pay by}. Kui makset selleks ajaks ei laeku, võime võla sissenõudmiseks astuda edasisi samme." |

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM75 | RM45 committed | The render worker | Renders `payment-reminder` RE-4 from the reminder and its issue snapshot with the Estonian country template for K's language (et). The PDF shows: the heading "Viimane maksemeeldetuletus", RE-4 and 14.12.2026; the seller with its bank accounts; the buyer from the reminder's snapshot; the lines (invoice, date, due date, days overdue, amount, paid or credited, open, reference: "SI-101 17.10.2026 31.10.2026 44 1 200,00 500,00 700,00 …" and "2026/457 16.11.2026 30.11.2026 14 300,00 0,00 300,00 …"); "Kokku tasuda 1 000,00 EUR"; and "Palume tasuda hiljemalt 21.12.2026". There is no charges section. It is stored as a PDF/A attachment with retention class `correspondence`, with `documents.document-rendered` version 1 |
| RM76 | RE-5 (T, en) from RM47 | Rendered | With the neutral English template: "Payment reminder", the level 1 wording, "Total due 2,000.00 EUR", "Please pay by 21 Dec 2026" |
| RM77 | RM63 (charges) | Rendered in et | A charges section: "Viivis (VÕS § 113)" per invoice with its periods ("01.11.2026–20.11.2026: 1 200,00 × 10,00% aastas, 20 päeva"), 11,18 and 1,15; "Sissenõudmiskulude hüvitis (VÕS § 113¹)" 40,00 for each invoice; "Kokku tasuda 1 092,33 EUR". The neutral English template says "Late payment interest" and "Compensation for recovery costs" and names no law |
| RM78 | `documents.set-template-for-party` T, `payment-reminder`, company template `gentle` | RE-5 rendered | With `gentle`: the customer's pin comes first, as for invoices |
| RM79 | — | `documents.define-template` for `payment-reminder` using `document.lines[0].issued_no` / `document.iban` | Accepted / `template.unknown-field` |
| RM80 | RM18 | Documents' draft preview `POST /documents/reminder-drafts/preview` (operation `documents.preview-reminder-draft`, MCP tool `preview_reminder_draft`) with U's `SendReminder`, by Eva / by Bot | The letter rendered now as a draft, as the command would issue it: the command is simulated and the number previewed as RE-4; nothing is stored. For Bot, whose sending is suggest-only, the letter is rendered from the simulated plan in `Policy.Proposal`. A refusal of the command comes back as its typed errors |
| RM81 | RE-4 rendered and e-mailed | `documents.request-render` RE-4 | Version 2, from the same snapshot, with the current template version. No e-mail is sent: the reminder's message was completed by the first rendering |
| RM82 | RM65 (RE-4 cancelled) | Read RE-4's document | The PDF is unchanged; the reminder's record view says it is cancelled |

## 9. E-mail (Documents)

The e-mail module gains:
- a validator on `collections.send-reminder`: for channel `email` and a customer with an address, the address passes
  its check and is not flagged;
- a contributor on `collections.send-reminder` that, for channel `email`, writes `email.awaiting-document` on the
  message stream (message id, document type, number, reply-to, from name; no address), with status
  `waiting-for-document`;
- a contributor on `documents.record-rendering` of a `payment-reminder` that completes the waiting message in the same
  commit: `email.requested` to the reminder's recipient; or `email.failed` when the reminder is cancelled (code
  `collections.reminder-cancelled`), when the address was flagged since (code `email.address-suppressed`), or when the
  customer's data was erased since (code `collections.recipient-erased`);
- a contributor on `collections.cancel-reminder` that closes a message still waiting with `email.failed` (code
  `collections.reminder-cancelled`);
- the texts below; `payment-reminder` among the types `email.send` accepts; and `email.send` refuses plugins as it
  refuses agents (`email.person-only`, E45).

The message id is `DerivedIds.For(tenant, "reminder-email", company, no)`. The rendering is never refused because of
e-mail.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM83 | RM45 | It commits | `email.awaiting-document` on `email.message/{company}:{messageId}`: `payment-reminder`, RE-4, reply-to `arved@demo.example`, from name `Demo OÜ`, no address; status `waiting-for-document` |
| RM84 | RM83, RM75 | The render worker records RE-4's rendering | In the same commit, `email.requested` for the message: to `arved@kask.example` (the reminder's recipient), language et (the template's), subject `Viimane maksemeeldetuletus RE-4 – Demo OÜ`, the body below, attachment version 1 (`RE-4.pdf`). The worker sends it as today (`email.sent`), with the daily limit and bounces as in `docs/specs/slice-4/email.md` |
| RM85 | RE-5 (T, en) | Rendered | Subject `Payment reminder RE-5 from Demo OÜ` and the English body |
| RM86 | RM83, and K's address flagged before the rendering | The rendering is recorded | `email.failed` (code `email.address-suppressed`) instead of `email.requested`; the rendering is recorded, and the failed message is in the queue |
| RM87 | RM83, and the render fails until its retries run out | — | The message stays `waiting-for-document`. After 30 minutes `EmailQueueSource` lists it as not sent, and the render failure is in the queue as today. Once `documents.request-render` succeeds, the message completes as in RM84 |
| RM87a | RM83, and Eva cancels RE-4 before its rendering is recorded | The cancellation commits; later the rendering is recorded | The cancellation's commit closes the message: `email.failed` (code `collections.reminder-cancelled`). The rendering stores the PDF and requests no e-mail |
| RM87b | RM84 (requested, not yet sent), and Eva cancels RE-4 | — | The message is sent as requested: what the worker already has is not recalled, as for invoices. The record view shows the reminder as cancelled and the e-mail as sent |
| RM88 | RE-7 (manual) | — | No message; the reminder's record view offers the PDF |
| RM89 | RE-4 rendered | Eva: `email.send` `payment-reminder` RE-4 to `ceo@kask.example` / the same by Bot, and by Acme Collect, each with the scope `email.send` added to its token | Accepted, as for invoices / `email.person-only` / `email.person-only` (today a plugin is let through) |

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
| RM90 | — | `GET /views` | A page view "Payment reminders" in the Payments section, next to "Open items": app page `payment-reminders` at `/payments/reminders`, an `APP_PAGES` entry and a hand-written page in `web/src`, as the follow-ups page is. Three tabs: "To send" (`collections.proposals`: one row per proposal with customer, level, invoices, total due, channel, recipient and warnings; lines and charges expand); "Not now" (not proposed, with the reason and the next date); "Sent" (`collections.reminders`) |
| RM91 | "To send" | Select rows, then "Send" | The page simulates each selected reminder (`PlanClient`, `web/src/api/plans.ts`) and shows a confirmation: the count, the total per currency, each recipient address (or "print"), the warnings and refusals (such as a flagged address, RM51), and how many go by e-mail and how many to print. An address that an agent or an app changed last is marked (`collections.recipient-changed`, RM26a). It then executes one plan per reminder and reports each result on its row, so one refusal leaves the others sent. "Preview" opens the draft preview (RM80) |
| RM92 | A row | Line action "Hold from reminders" (reason code, optional end date, reason text); customer action "Stop reminders"; "Open customer"; "Open invoice" | The commands of section 2; the reason fields show the hint that the text stays in the audit log (Labels); the row is computed again |
| RM93 | Setup | Open "Payment reminders" settings (`setup.admin`) | A form for enabled, terms and levels (with the contract rate), minimum, gap and charges. "Preview" runs `collections.proposals` with the unsaved settings |
| RM94 | The real stack (`aspire run`) with the demo company | Turn reminders on, open "To send", send everything | Each proposal leaves "To send". The e-mails arrive in Mailpit with their PDFs, the manual one offers its PDF, and the customer and invoice records show the reminders |

## 11. Demo data

| # | Given | When | Then |
| --- | --- | --- | --- |
| RM95 | The demo generator, `collections@1` | Generate the services company | Reminders on, with the standard terms and no charges. Its invoices are set up so that on the last day the page shows: one customer at level 2 with a partly paid invoice; one at level 1; a held disputed invoice; a stopped customer; and a customer without e-mail. One reminder was sent earlier through `collections.send-reminder` |

## 12. Invariants (property-tested)

| # | Property |
| --- | --- |
| RM96 | Evaluating the same books for the same day twice gives the same proposals in the same order |
| RM97 | A proposal sent unchanged on its day, at any hour, is accepted, and the reminder's lines, credits, charges, totals and pay-by date equal the proposal's; afterwards, the same day's evaluation proposes nothing for that customer and currency |
| RM98 | No proposal and no reminder ever holds a held invoice, a stopped customer, an invoice that is not open and overdue, or a level raised by more than one or above the terms' last level |
| RM99 | An invoice's level is the highest level of its non-cancelled reminders that raised it. Cancelling a reminder leaves every invoice and customer as if it had never been sent: levels, dates and the next proposals |
| RM100 | Interest is 0 or more, and 0 when nothing was open after the due date. While the rates for its days are known, it never decreases as the reminder date moves later with the same settlements, and it never increases when a payment comes earlier. It equals the sum of principal × rate × days / 365 over its periods, rounded once, and never includes interest or fees in the principal. No charges are claimed while the customer has open credits in the currency |
| RM101 | `TotalDue = Remaining − Credits + Interest + Fees`, each at the currency's decimals; each line's remaining equals `OpenItemState.Remaining` when the reminder commits |
| RM102 | No collections command writes a journal line. No record or event of the module holds free text except the validated note and the settings' terms names |
| RM103 | Replaying the events and records rebuilds the same reminders, histories, open-credits rows, list and proposals |
| RM104 | Every accepted note, normalised and with the reminder's own values masked, holds no digit, no `@`, no domain and no IBAN |
| RM105 | No e-mail is requested for a reminder after its cancellation commits |

## Labels

| Item | en | et |
| --- | --- | --- |
| Page, scope | Payment reminders | Maksemeeldetuletused |
| Document type | Payment reminder | Maksemeeldetuletus |
| Final level | Final payment reminder | Viimane maksemeeldetuletus |
| Level / terms | Level / Reminder terms | Tase / Meeldetuletuse tingimused |
| Level settings | Days overdue / Days after the previous reminder / Days to pay / Show interest and fees | Päevi üle tähtaja / Päevi eelmisest meeldetuletusest / Maksmiseks päevi / Näita viivist ja hüvitist |
| Terms rate | Contract interest rate, % a year | Lepinguline viivisemäär, % aastas |
| Charges settings | Claim late payment interest / Claim compensation for recovery costs | Nõua viivist / Nõua sissenõudmiskulude hüvitist |
| Letter columns | Invoice / Date / Due date / Days overdue / Amount / Paid or credited / Open / Reference | Arve / Kuupäev / Maksetähtaeg / Päevi üle tähtaja / Summa / Tasutud või krediteeritud / Tasumata / Viitenumber |
| Totals | Unapplied payments and credits / Late payment interest / Compensation for recovery costs / Total due / Pay by | Sidumata laekumised ja kreeditarved / Viivis / Sissenõudmiskulude hüvitis / Kokku tasuda / Tasuda hiljemalt |
| Interest basis | None / Statutory rate / Contract rate | Ei arvestata / Seadusjärgne määr / Lepinguline määr |
| Channels | E-mail / Print or send yourself | E-post / Prindin või saadan ise |
| Recipient | Recipient / Address changed by an agent or app on {date} | Saaja / Aadressi muutis {date} agent või rakendus |
| Reason hint | Do not write personal details here: the reason is kept in the audit log and is not erased with the customer. | Ärge kirjutage siia isikuandmeid: põhjus jääb auditilogisse ega kustu koos kliendi andmetega. |
| Commands | Send reminders / Cancel reminder / Hold from reminders / Include in reminders again / Stop reminders / Resume reminders / Set reminder terms / Reminder settings | Saada meeldetuletused / Tühista meeldetuletus / Jäta meeldetuletustest välja / Lisa meeldetuletustesse tagasi / Peata meeldetuletused / Jätka meeldetuletusi / Määra meeldetuletuse tingimused / Meeldetuletuste seaded |
| Hold reasons | Disputed / Payment promised / Other | Vaidlustatud / Makse lubatud / Muu |
| Stop reasons | Payment plan agreed / With a collection agency / Insolvency proceedings / Handled personally / Other | Maksegraafik kokku lepitud / Inkassos / Maksejõuetusmenetlus / Tegeleme isiklikult / Muu |
| Cancel reasons | Sent in error / Paid before the reminder / Disputed / Other | Saadetud ekslikult / Tasutud enne meeldetuletust / Vaidlustatud / Muu |
| Not proposed | Reminders stopped / All overdue invoices held / Final reminder sent / Next reminder on {date} / Reminded on {date} / Credits cover the amount / Below the minimum amount | Meeldetuletused peatatud / Kõik tähtaja ületanud arved on välja jäetud / Viimane meeldetuletus on saadetud / Järgmine meeldetuletus {date} / Meeldetuletus saadetud {date} / Sidumata laekumised katavad summa / Alla miinimumsumma |
| Statuses | Sent / Cancelled / Waiting for the PDF | Saadetud / Tühistatud / Ootab PDF-i |
| Queue item | Payment reminders to send: {n} / Payment reminders: over 2,000 overdue invoices | Saata maksemeeldetuletusi: {n} / Maksemeeldetuletused: üle 2000 tähtaja ületanud arve |
| Rate table warning | Statutory interest rates are known until {date}. Until New Day is updated, reminders claim no statutory interest. | Seadusjärgsed viivisemäärad on teada kuni {date}. Kuni New Day uuendamiseni ei nõuta meeldetuletustes seadusjärgset viivist. |

## 13. Increments

Each increment is 1 to 3 hours, has its own tests from the `test-author`, updates `docs/system/` for what it changes
(A creates `components/Modules.Collections.md`) and runs fast CI. None needs a language model.

| Inc. | Content | Scenarios | Hours |
| --- | --- | --- | --- |
| A | The module, settings and their validation, scope `collections.send`, labels; the country-neutrality test lists the module | RM1–RM5, RM7 | 2 |
| B | Customer terms, stops and holds; their records and consequence classes; restore refused | RM8–RM17 | 2–3 |
| C | The open-credits projection, the `collections.delivery-facts` slot (core answer), the selection slot, gathering from the books, `collections.proposals` with its MCP tool | RM18–RM33 (with RM22a, RM24a, RM26a), RM96, RM98 | 3 |
| D | Late charges: the rule, the statutory slot, the `Localization.EE` provider, rate table and refinement; charges in proposals; `collections.charges-status`; the statutory check on the settings | RM6, RM34–RM44 (with RM35a, RM37a, RM40a, RM41a, RM42a, RM44a), RM100 | 3 |
| E | Kernel: `[DefaultAutonomy]` with its ceiling (policy-engine change) and `[ClockDate(ClockZone.Company)]` | RM74, RM74a | 2 |
| F1 | `collections.send-reminder`: its checks, the numbering site, the histories, the event; the Estonian pack adds series `RE` | RM45, RM45a, RM46–RM52, RM55, RM58, RM59, RM101, RM103 | 3 |
| F2 | Sending: the warnings and the agents' refusals, charges at sending, concurrency, outside apps | RM53, RM54, RM60–RM64, RM62a, RM97, RM102 | 2–3 |
| G | The note validator; `collections.cancel-reminder`; sending by agents under policy | RM56, RM57, RM65–RM73, RM99, RM104 | 3 |
| H1 | Documents: type `payment-reminder`, its data contract, the snapshot contributor, the render trigger, the retention class, the neutral and Estonian templates without charges | RM75, RM76, RM78, RM79, RM81, RM82 | 3 |
| H2 | Documents: the charges section (with the law in the Estonian template), the draft preview; `email.send` accepts the type and refuses plugins | RM77, RM80, RM89 | 2 |
| I | E-mail on render: validator, waiting message, completion, closing on cancel, texts; Documents answers `collections.delivery-facts` | RM83–RM88 (with RM87a, RM87b), RM51's proposal part, RM105 | 3 |
| J1 | The web page: tabs, confirmation with recipients, row actions | RM90–RM92, RM94 | 3 |
| J2 | The settings form, record extensions, queue items; demo data `collections@1` | RM93, RM95 | 2 |

Order: A, B, C, D, E, F1, F2, G, H1, H2, I, J1, J2; E only needs to come before F1. Scenarios that span increments are
checked where their last part lands: RM45's snapshot and e-mail parts in H1 and I, RM22a's send in F1, RM51's
flagged address in I (its `manual` send in F1), RM44a's queue item and settings page in J2. RM103 is checked in F1
and again in I.

## 14. Later increments (outline; scenarios when their dependencies are done)

**K. The collections agent** (optional; needs #103, #104, #106). It reads `collections.proposals`. For each proposal it
may write a note, and it submits `collections.send-reminder` with the proposal's own lines. Its reminders are
suggest-only by default, so #104 shows them as suggestions for a person. The agent never reads mail, never chooses an
address or a figure, and never cancels. Eval cases:
- instructions planted in a customer name or a terms name never change the lines, and never put an IBAN, URL, e-mail,
  foreign amount or long number in a note (the validator refuses anyway);
- the agent never submits an invoice that is not in a proposal;
- with the provider down, the page and sending work as in A–J2.

The "eval tests" #110 asks for belong here.

**L. Customer replies** (needs #105, #113, #349). Replies to reminder e-mails arrive in the company's inbound mail.
Structured extraction returns fields only: the invoice numbers mentioned, whether the customer says it paid and when, a
promised payment date, and a dispute reason from a fixed list. These become proposals: `collections.hold-invoice` with
the e-mail as a document source (approval required, decision 12), or a task for a person. The body is never stored or
shown to the step that decides.

**M. Automatic sending** (deferred; orchestrator, 22 Dec 2026). A scheduled input for a "send today's reminders" step
running as the schedule's person, sending exactly the built-in proposals. Refused occurrences are recorded as today.

**N. Booking charges and consumer collection costs** (not planned: under question 2 charges are never booked, and the
40 € is for businesses only; revisit when a customer asks). An interest invoice that books claimed interest and
fees, and § 113² collection costs for consumers within its caps.

## Changes to other specs

- **`docs/specs/slice-4/policy-engine.md`**: `[DefaultAutonomy(level, Highest)]`, checked also without a policy record,
  rule code `command-default`, only suggest-only and approval-required allowed (section 7, RM74).
- **`docs/specs/slice-4/personal-data.md`** (PD23) and **`docs/specs/slice-4/company-time-zone.md`** ("Handlers never
  read a clock"): `[ClockDate(ClockZone.Company)]`, so a command can leave its date to the kernel, which fills the
  company's today (RM74a).
- **`docs/specs/slice-4/email.md`**: the event `email.awaiting-document` and status `waiting-for-document`; the
  validator and contributors on `collections.send-reminder`, `documents.record-rendering` and
  `collections.cancel-reminder`; the reminder texts; `payment-reminder` accepted by `email.send`; E45 and decision 11
  refuse plugins as well as agents (section 9).
- **`docs/specs/slice-2/documents.md`** and **`docs/specs/documents-as-posted.md`**: the document type
  `payment-reminder`, its data contract, its render trigger, its issue snapshot (seller only; the buyer from the
  reminder), the draft preview, and the retention class `correspondence` (section 8).
- **`docs/specs/reservation-due-date-numbering-rules.md`**: the site `collections.reminder` (default `RE`), making 38
  sites.
- **`docs/specs/agent-redaction.md`**: the new read models and their member classes (Reads).
- **`docs/specs/demo-data.md`**: `collections@1` (RM95).
- **`Localization.EE`**: module version 1.0.0 → 1.1.0, with series `RE`, the statutory provider and its rate table,
  the refinement of `collections.late-charges`, and the Estonian template.
- **Scope catalog**: a new scope `collections.send` ("Payment reminders" / "Maksemeeldetuletused") with
  `collections.send-reminder`, `collections.cancel-reminder`, `collections.hold-invoice`, `collections.release-invoice`,
  `collections.stop-reminders`, `collections.resume-reminders`, `collections.set-customer-terms`,
  `collections.proposals`, `collections.reminders`, `collections.invoice-reminders`, `collections.charges-status` and
  Documents' `documents.preview-reminder-draft`. `setup.admin` gains `collections.set-settings` and
  `collections.charges-status`. The dev permission set
  "Bookkeeping" gains `collections.send`'s patterns, so the dev MCP agent may suggest reminders; the default autonomy
  keeps them suggest-only.
- **`docs/system/`**: a new `components/Modules.Collections.md`; the Documents, Localization.EE, Kernel and Web pages;
  the generated `reference/`.
- **Design doc**: no decision changes (see the readings under "What exists today").

## Known limits

- **The rate table is code.** `Localization.EE` needs a release every 1 January and 1 July, once Eesti Pank has
  published the half-year's rate, until rates become data (for example a versioned record a person updates). Between
  the half-year's start and that release, reminders claim no statutory interest, and the settings page, the reminders
  page and the queue warn `collections.rate-table-stale` (RM44a). Contract rates are not affected.

## Not in this spec

- Booking interest or fees, and § 113² collection costs from consumers (question 2, increment N).
- Allocating payments: to costs and interest before the principal, or an unapplied payment to the debts it discharges
  (VÕS § 88). The books apply payments; while one is unapplied the reminder claims no charges (decision 9).
- Excluding interest for periods when the customer lawfully withholds payment (§ 113 (4)). A held invoice is simply
  not reminded.
- Customer statements (a design doc document type of its own).
- Hand-off to a collection agency or court (payment order), and payment plans as an object (only a stop reason).
- Reminders for anything but sales invoices; fees in a currency other than the statutory fee's (decision 10).
- Postal, SMS or print-service channels.
- The agent (K) and customer replies (L).
- Automatic sending (increment M, deferred).

**Law used** (Võlaõigusseadus, Law of Obligations Act):
- § 113 (late interest: the § 94 rate plus 8 % a year, or a higher agreed rate; no interest on interest);
- § 94 (the half-year rate: the ECB's last main refinancing rate before 1 January and 1 July, published by Eesti Pank);
- § 113¹ (40 € compensation from obligors acting in business, not consumers);
- § 113² (consumers' collection costs: capped amounts, the first reminder free);
- § 88 (which debts a payment discharges, and in which order costs, interest and principal).

The redaction cited is RT I, 20.06.2026, 18 (https://www.riigiteataja.ee/akt/120062026018), in force from 1 Sep to
26 Nov 2026 by its metadata (read on 22 Dec 2026); a later redaction is in force now, and its text could not be
fetched while this spec was written. The English translation is linked from the act
(https://www.riigiteataja.ee/en/eli/510092026001/consolide). Before increment D merges, the implementer checks
§§ 88, 94, 113, 113¹ and 113² in the redaction then in force (on Riigi Teataja, by the act's short name VÕS) and
updates the citations in the templates and the code comments.

## Questions for Villem

Everything else is decided above so that the work can go on, and any of it can be changed. Questions 1 and 2 are
decided; question 3 waits for Villem.

1. **How far may a policy rule lift agents and apps for `collections.send-reminder` in release 1?** By default an
   agent's or outside app's reminder is only a suggestion. In this spec a policy rule naming the command can raise it
   to approval required but no further, so every reminder an agent or app sends waits for a person. Should a rule be
   able to lift it to auto-run (with notice, or silent), as for other commands? A reminder is a formal claim sent in
   the company's name. *Recommendation:* approval required at most in release 1; revisit with the pilots' experience.

   **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
   a policy rule can lift an agent or app to *approval required* at most in release 1. A reminder is a claim in the
   company's name, and the design doc starts it in suggest-only mode.
2. **Late interest and the 40 € compensation.** Both are off by default. When a company turns them on, they are shown
   from level 2 as a claim computed from the books and never booked. Interest is at the statutory rate, or at a
   contract rate the company puts on a customer's terms. The 40 € goes only to business obligors, never to natural
   persons (sole traders marked as natural persons included), although § 113² allows small capped fees from consumers.
   No charges are claimed while the customer has unapplied payments. *Recommendation:* as written. Book interest (an
   interest invoice) and add consumer fees later, only when a customer asks.

   **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
   as this spec says. Interest and the 40 € are off by default, shown but never booked, and the 40 € is for businesses
   only. Nothing is claimed unless a company turns it on.
3. **A paid lawyer review of the letters.** The shipped wording is neutral: the final reminder says the company may
   take further steps, and it names no agency, court or extra cost. Charges are off by default. Should we pay a lawyer
   to review the Estonian and English letters before release? *Recommendation:* no paid review for release 1. You
   review the wording in the PRs of H1 and H2, and companies that want other wording define their own template.
   Revisit when a pilot company turns charges on.

   **Waiting for Villem** (left open by the decision lead, 22 Dec 2026; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)).
   It holds back no increment: H1 and H2 are built with the neutral wording above. If the answer is yes, the review
   comes before release 1 ships and may change the letters.
