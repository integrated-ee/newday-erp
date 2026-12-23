# CRM (`src/NewDay.Modules.Crm`)

> Contacts (companies and the people in them), interactions (calls, meetings, emails, tasks), opportunities in a
> pipeline of stages, and sales quotes. A quote never touches the ledger: an accepted quote proposes a
> `sales.post-invoice`, and the module fills, checks and links that invoice through hooks on the Sales command. People
> use it through the web (contact, opportunity and quote records), agents through MCP. Depends on Finance (company,
> currencies, the tax engine through `SalesLineChecks`) and Sales (customers, `PostSalesInvoice`). Country-neutral.
> Quote commands and events carry the `sales.*` contract prefix but live in this module.

**Specs:** [slice-2/crm.md](../../specs/slice-2/crm.md) (scenarios R1–R57, R28a–R28g),
[vat-from-item.md](../../specs/vat-from-item.md) (quote lines' tax category defaulting),
[slice-4/personal-data.md](../../specs/slice-4/personal-data.md), [list-usability-2.md](../../specs/list-usability-2.md).
**ADRs:** [0012 CRM contacts, opportunities, quotes](../../adr/0012-crm-contacts-opportunities-quotes.md),
[0006 master data](../../adr/0006-master-data-projections-simulate.md), [0015 list indexes](../../adr/0015-list-indexes.md),
[0024 personal data crypto-shredding](../../adr/0024-personal-data-crypto-shredding.md).
**Reference:** [commands and events](../reference/crm.md) (generated; quote commands appear under the `sales` prefix).

## Concepts

- **Contact** — versioned record, kind `Company` or `Person`. A person may belong to a company contact; only a company
  has a registration number. May be linked to customers and vendors (`PartyRef` kind `customer`/`vendor`).
- **Pipeline** — the company's ordered stages (code `^[A-Z0-9_-]{1,20}$`, name, probability 0–100). Default when none
  is defined: `QUALIFY` 10, `ANALYSIS` 25, `PROPOSAL` 50, `NEGOTIATION` 75 (`CrmDefaults.Pipeline`).
- **Opportunity** — a deal with a contact, amount and currency, expected close date, stage, owner; status `Open`,
  `Won`, `Lost`.
- **Interaction** — `Call`, `Meeting`, `Email` (need `occurredAt`) or `Task` (may have a due date and be completed);
  logged on a contact, an opportunity or both.
- **Owner** — a principal id; defaults to the on-behalf-of principal, else the actor.
- **Quote** — status `Draft` → `Sent` → `Accepted` / `Declined` / `Expired`; revisions from 1. The number from series
  `SQ` is drawn at the first issue and kept by every revision; shown as `SQ-1`, then `SQ-1/2` (`SalesQuotes.DisplayNo`).

## Streams and state

Keys are `{company}:{id}` unless noted.

| Stream / record | Kind | State |
|---|---|---|
| `crm.contact/{company}:{contactId}` | versioned record | `ContactState` (name, job title, email, phone, registration number, address are personal data of subject `contact`) |
| `crm.pipeline/{company}` | versioned record | `PipelineState` |
| `crm.opportunity/{company}:{opportunityId}` | event stream | `OpportunityState` (`OpportunityHandlers.Apply`) |
| `crm.interaction/{company}:{interactionId}` | event stream | `InteractionState` (`InteractionHandlers.Apply`) |
| `sales.quote/{company}:{quoteId}` | event stream | `SalesQuoteState` (`QuoteHandlers.Apply`); `CustomerName` is personal data of subject `customer` |

List indexes (ADR 0015), all partitioned by company:

| Index | Over | Partitions / sort keys |
|---|---|---|
| `crm.contact-list` | contacts | name (personal text); `kind`, `company-contact` |
| `crm.opportunity-list` (v3) | opportunities | expected close date descending + name; `contact`, `stage`, `status`, `owner`; `name` sort |
| `crm.interaction-list` | interactions | time (occurred or due); `contact`, `opportunity` |
| `crm.quote-list` (v3) | quotes | quote key; `customer`, `opportunity`, `status`; sorts `number`, `customerName`, `validUntil` |
| `crm.contact-lookup`, `crm.opportunity-lookup`, `crm.interaction-lookup`, `crm.quote-lookup` | — | lookup entries (contact and quote lookups use personal-text keys) |

## Commands

### Contacts and pipeline

| Command | What it does | Main errors |
|---|---|---|
| `contact.create` | Version 1 of a contact; blank optional texts are stored as null. | `finance.company-not-found`, `contact.id-required`, `contact.name-required`, `contact.email-invalid` (no `@`), `contact.company-for-persons-only`, `contact.registration-number-for-companies-only`, `contact.company-not-found`, `contact.not-a-company`, `contact.exists` |
| `contact.update` | Left out keeps; null or blank clears (name keeps on null). Only fields the command changes are re-checked, so older contacts stay editable. No change → nothing saved. | `contact.not-found`, `contact.name-required`, `contact.email-invalid`, kind-field errors, `contact.version-conflict` |
| `contact.restore-version` | Saves an older version's data as a new version (the change log keeps every version). | `contact.not-found`, `contact.version-not-found`, `contact.version-conflict` |
| `contact.link-party` / `contact.unlink-party` | Adds or removes a `customer`/`vendor` link. Linking twice saves nothing. A customer must exist; a vendor id is not checked. | `contact.party-kind-unknown`, `sales.customer-not-found`, `contact.party-not-linked` |
| `crm.define-pipeline` | Replaces the stage list; identical list saves nothing. | `pipeline.no-stages`, `pipeline.stage-code-invalid`, `pipeline.duplicate-stage`, `pipeline.stage-name-required`, `pipeline.probability-invalid` |

The kernel's generic `record.restore-version` is refused for contacts by the validator `GenericRestoreGuard`
(`contact.restore-through-contact-command`).

### Opportunities and interactions

| Command | Event | Main errors |
|---|---|---|
| `crm.create-opportunity` | `crm.opportunity-created` (stage defaults to the pipeline's first) | `opportunity.id-required`, `opportunity.name-required`, `contact.not-found`, `finance.currency-not-found`, `opportunity.amount-invalid` (negative or beyond currency precision), `opportunity.stage-not-found`, `opportunity.exists` |
| `crm.update-opportunity` | `crm.opportunity-updated` (whole new content; none if unchanged) | `opportunity.not-found`, `opportunity.closed` (suggests reopen), name/contact/amount errors |
| `crm.move-opportunity` | `crm.opportunity-stage-changed` {from, to}; none if same stage | stage checked against the current pipeline first (R16), then open |
| `crm.win-opportunity` | `crm.opportunity-won` | `opportunity.closed` |
| `crm.lose-opportunity` | `crm.opportunity-lost` | `opportunity.closed`, `opportunity.reason-required` |
| `crm.reopen-opportunity` | `crm.opportunity-reopened` (stage given or first) | `opportunity.not-closed`, `opportunity.stage-not-found` |
| `crm.log-interaction` | `crm.interaction-logged` (times stored as UTC) | `interaction.id-required`, `interaction.subject-required`, `interaction.occurred-at-required`, `interaction.due-date-for-tasks-only`, `interaction.contact-or-opportunity-required`, `contact.not-found`, `opportunity.not-found`, `interaction.exists` |
| `crm.complete-task` | `crm.task-completed` | `interaction.not-found`, `interaction.not-a-task`, `interaction.task-already-completed` |

Reopen is the compensating command of win and lose. None of these post to the ledger.

### Quotes

| Command | Event | Rules |
|---|---|---|
| `sales.create-quote` | `sales.quote-created` | Customer exists; lines (≥ 1; description; quantity > 0 and < 10¹², ≤ 6 decimals; unit price ≥ 0 and < 10¹², ≤ 6 decimals); valid-until ≥ quote date; currency exists (null = base); contact/opportunity exist. Each line is checked and taxed by `SalesLineChecks.Check` with the quote date as tax point, so the quote has the invoice's totals. A line that names a shipment (the invoice's line record carries `shipmentNo` and `shipmentLineNo` since orders O2) is refused `sales.shipment-matching-unavailable`. |
| `sales.update-quote` | `sales.quote-updated` (whole content; none if unchanged) | Draft only (`quote.not-draft`, suggests revise). Null keeps; empty text/`Guid.Empty` clears reference/contact/opportunity. |
| `sales.issue-quote` | `sales.quote-issued` {no, revision} | Draft only. Recalculates the lines as the invoice would: `quote.lines-outdated` if amount, category, rate or tax differ from the stored lines (R28g); `quote.nothing-to-invoice` if every line is zero. First issue draws from series `SQ` (`Decision.WithNumber`); a refusal draws nothing. |
| `sales.accept-quote` | `sales.quote-accepted` | Sent only (`quote.not-sent`); `quote.accepted-before-quote-date`; `quote.validity-passed` (suggests revise). |
| `sales.decline-quote` | `sales.quote-declined` | Sent only. |
| `sales.expire-quote` | `sales.quote-expired` | Sent only; `quote.still-valid` unless `asOf` > valid-until. |
| `sales.revise-quote` | `sales.quote-revised` {revision + 1} | From sent, declined or expired (`quote.not-revisable`); back to draft, keeps the number. |

**Invoice from a quote** (spec R37, open question 1). `sales.post-invoice` with `QuoteId` set is handled by Sales; this
module hooks it:

- `InvoiceDefaulter` (`ICommandDefaulter<PostSalesInvoice>`): when the command has no lines, fills the quote's lines
  (tax category passed only when the quote line named it, so defaulting reruns), currency and reference.
- `InvoiceValidator` (`ICommandValidator<PostSalesInvoice>`): `quote.not-found`, `quote.already-invoiced`,
  `quote.not-accepted`, `quote.customer-mismatch`, `quote.currency-mismatch`.
- `InvoiceContributor` (`IContributor<PostSalesInvoice>`): emits `sales.quote-invoiced` {quoteId, invoice no.} into the
  quote stream in the same step.

`SalesQuotes.InvoiceProposal` builds that command (no lines, quote id set). The ledger postings are the invoice's
(see [Modules.Sales](Modules.Sales.md)).

## Events

All events are folded only by this module's own state; no other module consumes them. `sales.quote-invoiced` is
written by the invoice contributor above, in the `sales.post-invoice` step.

## Read side

| Name | Kind | What it shows |
|---|---|---|
| `contact` | record (history, restore) | contact with company name and linked parties; actions log interaction, new opportunity, edit, link party; restore through `contact.restore-version` |
| `opportunity` | record | opportunity with contact and stage name; actions move/win/lose/new quote when open, log interaction, reopen when won or lost |
| `interaction` | record | interaction; complete-task when open |
| `sales-quote` | record | quote with lines, totals, status; actions issue (draft), accept/decline (sent), revise (sent/declined/expired), "Create invoice" = `sales.post-invoice` pre-filled (accepted, unless `notInvoiceable`) |
| `contact.list` | query | name, kind, company, job title, email, phone; filters `kind`, `companyContactId`; search name/company/email |
| `crm.opportunity-list` | query | default latest expected close first; filters contact, owner, stage, status, close-date range; search name and contact name |
| `crm.interaction-list` | query | newest first; filters `contactId`, `opportunityId` |
| `sales.quote-list` | query | number, customer, dates, totals, status; filters customer, opportunity, status, date ranges |
| `contact`, `opportunity`, `interaction`, `sales-quote`, `crm-stage` | lookups | `crm-stage` lists the current pipeline |

Views: forms `contact.create`, `crm.opportunity`, `crm.interaction`, `sales.quote`; grids `contact.list` and
`crm.opportunity-list` (section CRM), `sales.quote-list` (section Sales).

**Record existence probe (#745).** `contact`, `opportunity`, `interaction` and `sales-quote` say `GuidIds`: their reads
parse the id as a GUID and key it in "D" format, so the kernel's key-form probe (provenance sources, the activity log's
record filter) finds the record by any spelling of the GUID, from one state row, never running the full read.

## Extension points

- **Fills:** `PersonalDataSlots.Subjects` (`person-data.subjects`, chained) with `ContactPersonalData`: for subject
  kind `contact` it answers natural person = kind is `Person`, linked subjects = none, added to what a module before it
  said (#909).
- **Fills:** defaulter, validator and contributor on `sales.post-invoice` (above); validator on
  `record.restore-version`.
- **Uses:** number series `SQ` (`CrmNumberSeries.Quote`), defined per company by a country pack.
- **Declares:** none.

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `sales.issue-quote` (kind `sales.quote`, default SQ; the quote date, the customer, the quote currency), on first issue only. Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

None. `sales.expire-quote` can be run by the scheduler; no schedule is shipped.

## Invariants

| Invariant | Proved by |
|---|---|
| Random CRM and quote commands keep the kernel invariants and never post from a quote | `CrmPropertyTests.R41_…` |
| A quote's lines and totals equal the invoice it becomes, to the cent | `CrmPropertyTests.R42_…`, `QuoteInvoiceTests`, `QuoteVatFromItemTests` |
| Replaying the CRM event log rebuilds identical state | `CrmPropertyTests.Replaying_the_crm_event_log_rebuilds_identical_state` |
| Contact versions are gapless, whole and restorable | `ContactVersionPropertyTests.R52_…` |
| A quote is invoiced at most once and only when accepted | `QuoteInvoiceabilityTests`, `QuoteInvoiceTests` |
| Retries return the stored result | `CrmRetryTests` |
| In-memory and PostgreSQL kernels agree | `CrmKernelParityTests` |

## Quotes refuse person texts (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md). `sales.create-quote` and `sales.update-quote` refuse a line with `personText`:
`quote.person-text-not-allowed` (`lines[i].personText`, rule `quote-no-person-text`). Quotes never name employees.

## Known limits and follow-ups

- Vendor links are not checked for existence (spec open question 3).
- Crediting an invoice made from a quote does not clear the quote's `InvoiceNo`; the quote stays invoiced.
- The opportunity list's stage filter offers the default stage codes (`FixedCodes`), not a redefined pipeline's.
- `ContactPersonalData` reports no linked subjects, although a contact can be linked to customers.
- Quotes have no printable document yet: the Documents module renders only posted sales documents.

## Language-aware lists and accent-insensitive lookups (#327)

Names in the company's collation ([list-usability-2 section 7](../../specs/list-usability-2.md)): `crm.contact-list` (v2, the name prefix), `crm.opportunity-list` (v4, the
default key's name part and the `name` sort), `crm.quote-list` (v4, the `customerName` sort), and the display order of
`crm.contact-lookup`, `crm.opportunity-lookup` and `crm.interaction-lookup` (v3; the lookups read the collation with
`ReadScope.CollationAsync` to merge in the same order). In an Estonian company Š, Z, Ž sort between S and T and Õ, Ä,
Ö, Ü after W.


Spec [list-usability-2 section 7](../../specs/list-usability-2.md): lookup word keys are folded (`ListKeys.SearchFold`, marks off), so the contact, opportunity, interaction and quote lookups raised their definition version to 2
and are rebuilt on the next start; a search without accents (`pohja`) finds accented options. Their sort keys are
unchanged (names in this module's lists keep the invariant order; a collated order can follow with the same overload).
