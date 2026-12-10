# Slice 2 — CRM: contacts, interactions, opportunities and quotes

**Goal.** A service company keeps its contacts (companies and the people in them), logs calls,
meetings, emails and tasks, follows its deals through a pipeline of stages it defines, and sends
quotes whose totals are exactly the invoice they become. Accepting a quote proposes the invoice;
the user simulates it and posts it through the existing `sales.post-invoice`. A quote never
touches the ledger.

**Status.** Draft by the test author, 6 Nov 2026; completed 10 Nov 2026 (R51–R57); R28a–R28g added 2 Dec 2026 (#230). Agents build from it at once; Villem reviews it
afterwards and changes become follow-up issues.

**Issues.** #72 (basic CRM: interactions, opportunities and quotes) and the contacts part of #60
(companies and persons). Vendors (#60's other part) are built by the purchases stream (#66) at the
same time, so a contact links to a vendor only by party id. Email sync, campaigns and marketing
are not in this slice.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then**
events, record versions, journal lines or a typed error (`code`, field). Every scenario is also run
as a simulation first: simulate returns exactly what execute writes and writes nothing (K3).
Company EE with the Estonian pack, customer C (`Acme OÜ`, DOMESTIC), posting date 5 Nov 2026,
actor `test-user` unless stated.

## Where it lives

- A new module **`NewDay.Modules.Crm`** (module name `crm`), country-neutral, depending on Finance
  (tax engine, currencies) and Sales (customers, the sales line, `sales.post-invoice`). It holds
  contacts, interactions, opportunities, the pipeline and quotes.
- Contract names follow the area, as Sales does with `customer.*`: contacts are `contact.*`,
  interactions, opportunities and the pipeline are `crm.*`, and quotes are `sales.*-quote`, because
  the design doc names `sales.issue-quote` (Documents tab, "Document types").
- Scopes: `contact.*` and `crm.*` → new scope **`crm.write`** ("Manage contacts, interactions and
  opportunities"); quotes fall under `sales.*` → `sales.post`. The dev permission set "Bookkeeping"
  adds `contact.*` and `crm.*`; the web app asks for `crm.write`.
- Storage (ADR 0006): contacts and the pipeline are **versioned records** (`crm.contact`,
  `crm.pipeline`); interactions, opportunities and quotes are **event-sourced documents**
  (`crm.interaction`, `crm.opportunity`, `sales.quote`), keyed `{company}:{id}`. Every history
  view comes from the change log or the events.
- Quote numbers come from series **`SQ`** (`CrmNumberSeries.Quote`); the Estonian pack defines it
  with prefix `SQ-`.

## 1. Contacts (versioned master data)

A contact is a company or a person. A person may belong to a company contact. A contact may be
linked to parties: a customer (checked) or a vendor (by id only, see open question 3).

| # | Given | When | Then |
| --- | --- | --- | --- |
| R1 | Company set up | `contact.create` company contact K "Põhja Puit OÜ", reg. no 10000002, email `info@pohjapuit.ee` | Record `crm.contact/{company}:K` version 1: kind `company`, the texts, no parties; no events |
| R2 | Company contact K | `contact.create` person P "Mari Maasikas", company K, job title "CFO", email | Version 1 with `companyContactId` K |
| R3 | — | Person with company contact X that does not exist; or whose "company" is person P | Refused `contact.company-not-found` / `contact.not-a-company` (field `companyContactId`) |
| R4 | — | Company contact with a company contact; person with a registration number | Refused `contact.company-for-persons-only` (field `companyContactId`) / `contact.registration-number-for-companies-only` (field `registrationNumber`) |
| R5 | — | Without a name; id empty; id already used; email without `@` | Refused `contact.name-required` (`name`), `contact.id-required` (`contactId`), `contact.exists` (`contactId`), `contact.email-invalid` (`email`) |
| R6 | Contact K version 1 | `contact.update` phone; then the same values again; then with `expectedVersion` 1; on an unknown id | Version 2, history shows actor, command, before and after; the repeat saves nothing; refused `contact.version-conflict` (`expectedVersion`); refused `contact.not-found` (`contactId`). Null keeps a field, an empty text (or an empty company id) clears it |
| R7 | Contact K version 2 | `contact.restore-version` 1; version 7 | Version 3 equal to version 1 apart from the version number (restoring a version equal to the current content saves nothing); refused `contact.version-not-found` (`version`); the generic `record.restore-version` on a contact is refused `contact.restore-through-contact-command` |
| R8 | Contact K, customer C | `contact.link-party` customer C; again; customer X unknown; kind `employee`; kind `vendor` V | Parties `[customer:C]`; the repeat saves nothing; refused `customer.not-found` (`partyId`); refused `contact.party-kind-unknown` (`partyKind`); vendor V linked without a check |
| R9 | K linked to C | `contact.unlink-party` C; then again | Parties empty; then refused `contact.party-not-linked` (`partyId`) |

## 2. Pipeline (settings record)

Stages are data: code, name, probability (0–100 %), in order. Won and lost are outcomes, not stages.

| # | Given | When | Then |
| --- | --- | --- | --- |
| R10 | No pipeline defined | Read the pipeline; `crm.define-pipeline` LEAD 5 %, PROPOSAL 50 % | The default pipeline is QUALIFY "Qualification" 10, ANALYSIS "Needs analysis" 25, PROPOSAL "Proposal" 50, NEGOTIATION "Negotiation" 75 (`CrmDefaults.Pipeline`); the define saves record `crm.pipeline/{company}` version 1 with the two stages; defining the same stages again saves nothing |
| R11 | — | No stages; two stages with code PROPOSAL; code `a b`; empty name; probability 101 | Refused `pipeline.no-stages` (`stages`), `pipeline.duplicate-stage` (`stages[1].code`), `pipeline.stage-code-invalid` (`stages[0].code`), `pipeline.stage-name-required` (`stages[0].name`), `pipeline.probability-invalid` (`stages[0].probability`) |
| R12 | Opportunity O in ANALYSIS | `crm.define-pipeline` without ANALYSIS | Accepted; O keeps stage ANALYSIS; moving O to ANALYSIS again is refused `opportunity.stage-not-found` |

## 3. Opportunities (event-sourced)

| # | Given | When | Then |
| --- | --- | --- | --- |
| R13 | Contact K, default pipeline | `crm.create-opportunity` O "Website rebuild", contact K, 12 000.00, close 15 Dec 2026, no stage, no owner, no currency | `crm.opportunity-created`: stage QUALIFY (first stage), currency EUR (base), owner `test-user` (the actor); no journal entries |
| R14 | — | An agent acting for `test-user` creates without an owner | Owner `test-user` (the person it acts for, not the agent) |
| R15 | — | Unknown contact; amount −1 or 1.005; currency XYZ; stage UNKNOWN; empty name; id reused | Refused `contact.not-found` (`contactId`), `opportunity.amount-invalid` (`amount`), `currency.not-found` (`currency`), `opportunity.stage-not-found` (`stage`), `opportunity.name-required` (`name`), `opportunity.exists` (`opportunityId`); an empty id `opportunity.id-required` (`opportunityId`) |
| R16 | O in QUALIFY | `crm.move-opportunity` PROPOSAL; again PROPOSAL; UNKNOWN | `crm.opportunity-stage-changed` (QUALIFY → PROPOSAL); the repeat emits nothing; refused `opportunity.stage-not-found` (`stage`). The stage is checked against the current pipeline first, so a stage that was removed is refused even for an opportunity still in it (R12) |
| R17 | O created, moved twice, won | History of O | Four changes, oldest first, each with its command name (`crm.create-opportunity`, `crm.move-opportunity` ×2, `crm.win-opportunity`), actor and event names |
| R18 | O open | `crm.win-opportunity` closed on 20 Nov, reason "Best offer"; then move or win again | `crm.opportunity-won`; status won; then refused `opportunity.closed` (`opportunityId`) |
| R19 | O open | `crm.lose-opportunity` without a reason; with reason "Price" | Refused `opportunity.reason-required` (`reason`); then `crm.opportunity-lost`, status lost, reason kept |
| R20 | O lost | `crm.reopen-opportunity` (no stage); reopen an open one | `crm.opportunity-reopened` into the first stage, status open, close date and reason cleared; refused `opportunity.not-closed` |
| R21 | O open | `crm.update-opportunity` amount 15 000.00; same values again; on a won O | `crm.opportunity-updated` with the whole new values; nothing; refused `opportunity.closed` |

## 4. Interactions (event-sourced)

Kinds: call, meeting, email (a note about an email; no sync in this slice) and task. Each is
logged on a contact, an opportunity or both, with who (owner, default the acting person) and when.

| # | Given | When | Then |
| --- | --- | --- | --- |
| R22 | Person P | `crm.log-interaction` call I1 with P at 2026-11-05T09:30Z, subject "Intro call", notes | `crm.interaction-logged` with the time in UTC, owner `test-user` |
| R23 | Opportunity O | Meeting on O only; an interaction on neither; unknown contact; unknown opportunity | Logged with O; refused `interaction.contact-or-opportunity-required` (`contactId`), `contact.not-found` (`contactId`), `opportunity.not-found` (`opportunityId`) |
| R24 | — | A call without a time; a call with a due date; an empty subject; id reused; id empty | Refused `interaction.occurred-at-required` (`occurredAt`), `interaction.due-date-for-tasks-only` (`dueDate`), `interaction.subject-required` (`subject`), `interaction.exists` (`interactionId`), `interaction.id-required` (`interactionId`) |
| R25 | Task T due 10 Nov on P | `crm.complete-task` T at 2026-11-09T15:00Z, outcome "Sent the offer"; again; on call I1; on an unknown id | `crm.task-completed`; refused `interaction.task-already-completed`, `interaction.not-a-task`, `interaction.not-found` (all `interactionId`) |
| R26 | — | A call at 2026-11-05T11:30+02:00 | Stored as 2026-11-05T09:30Z (the same instant, in UTC) |

## 5. Quotes (event-sourced, never posted)

A quote is a sales document: customer, quote date, valid-until date, currency, lines exactly like
sales invoice lines (`SalesLine`), an optional contact (the person it is for) and opportunity. Line
amount = quantity × unit price rounded half away from zero to the currency's precision; tax per
line by the finance tax engine with the quote date as the tax point (V1, V3). States: draft → sent
(`sales.issue-quote`) → accepted, declined or expired; a sent, declined or expired quote can be
revised into a new draft revision. The number is drawn from series SQ at the first issue and kept
by every revision; revision 1 shows as `SQ-1`, revision 2 as `SQ-1/2` (design doc: "Series plus
revision").

| # | Given | When | Then |
| --- | --- | --- | --- |
| R27 | Customer C | `sales.create-quote` Q, quote date 5 Nov, valid until 30 Nov, 3 × 100.00 and 1 × 50.00 at 24% | `sales.quote-created`: lines with amounts 300.00 and 50.00, tax 72.00 and 12.00; net 350.00, tax 84.00, total 434.00, currency EUR; state draft, no number; no journal entries, no number drawn |
| R28 | — | No lines; quantity 0; price −1; empty description; unknown customer; valid until 4 Nov; unknown tax category; unknown contact; unknown opportunity; unknown dimension value; id reused; id empty | Refused `quote.no-lines` (`lines`), `quote.quantity-invalid` (`lines[0].quantity`), `quote.unit-price-invalid` (`lines[0].unitPrice`), `quote.description-required` (`lines[0].description`), `customer.not-found` (`customerId`), `quote.valid-until-before-quote-date` (`validUntil`), a `tax.*` error (`lines[0].taxCategory`), `contact.not-found` (`contactId`), `opportunity.not-found` (`opportunityId`), a `dimension.*` error (`lines[0].dimensions…`), `quote.exists` (`quoteId`), `quote.id-required` (`quoteId`); every line error at once |
| R28a | Product group LICENCES with no general posting setup for DOMESTIC; RENTAL whose DOMESTIC row has no sales account; HARDWARE whose sales account 3010 is blocked (#230) | `sales.create-quote` or `sales.update-quote` with a line of each group (categories named) | Refused with the codes `sales.post-invoice` gives for the same lines, on the same field: `setup.missing-posting-setup`, `setup.missing-account` (both suggest `posting.set-general-setup`), `account.blocked`, each on `lines[i].productGroup`; every line error at once, together with the quote's own (e.g. `quote.quantity-invalid`). The check reads the posting setup through `PostingSetup.SalesAccount` and writes nothing to it |
| R28b | Draft Q (R27 lines); then `posting.set-general-setup` DOMESTIC × SERVICES without a sales account | `sales.issue-quote` Q; then the sales account set again and issue | Refused `setup.missing-account` (`lines[0].productGroup`, suggests `posting.set-general-setup`), no SQ number drawn, Q stays draft; then `sales.quote-issued` SQ-1. Accept is not checked again (it only records the customer's answer); a gap that appears after issue is reported by the invoice itself (open question 14) |
| R28c | — | Draft Q whose every line amounts to zero (price 0; 1 × 0.004 EUR; 1 × 0.4 JPY), then `sales.issue-quote`; a revision of a sent quote changed to all-zero lines, then issued; a quote with one zero line and one non-zero line | The draft is created (`sales.quote-created`, net 0.00: a draft may be unfinished); issue refused `quote.nothing-to-invoice` (`lines`, rule `amount-not-zero`, suggests `sales.update-quote`), no SQ number drawn (the next quote issued gets SQ-1), Q stays draft; the revision likewise stays a draft of revision 2; the mixed quote issues, and its invoice posts (open question 15) |
| R28d | Product group LICENCES with no default tax category | Quote with a LICENCES line naming no tax category | Refused `tax.no-default-category` (`lines[0].taxCategory`, suggests `posting.update-product-group`) with the same line errors as `sales.post-invoice` with that line: a quote line resolves its tax category exactly as an invoice line (`vat-from-item.md` T24); the quote is never left with a category the invoice could not resolve |
| R28e | Q accepted with all-zero lines (stored before #230); Q2 accepted (R27 lines) | Open the records; then `sales.post-invoice` from Q with lines given | Q does not offer "Create invoice" (it would be refused `invoice.nothing-to-post`); Q2 does, until invoiced (R47). Hiding the action is a UI gate only: an API or MCP caller that gives its own lines (R40) is not blocked, and that invoice posts and links to Q |
| R28f | Random lines: prices 0, sub-cent and normal, product groups with and without a sales account, named and defaulted tax categories, EUR, USD, JPY; random setup changes between draft and issue (a product group's default category, the sales account removed or restored, the revenue account blocked or unblocked, the global dimensions) | Create the quote, change the setup, issue; accept it and post the invoice from it | The quote is issued exactly when an invoice with the same lines posts **and** gets the quote's stored lines (amount, category, rate, tax); a refused create names the invoice's setup, account and tax errors on `lines[…]`; every issued quote, accepted, becomes an invoice that commits with the quote's net, tax and total (property: an issued quote is always invoiceable, at its own totals) |
| R28g | Draft Q with lines naming no tax category (SERVICES defaults to STANDARD: net 350.00, tax 84.00); then `posting.update-product-group` SERVICES default REDUCED-9 | `sales.issue-quote` Q; then `sales.update-quote` Q with the same lines, and issue; the same with lines that name STANDARD; a line with dimension DEPARTMENT=SALES and then `dimension.set-global` DEPARTMENT in slot 1 | Refused `quote.lines-outdated` (`lines`, rule `lines-current`, suggests `sales.update-quote`): recalculating the lines as the invoice would gives another category and tax than the draft stored, and issuing would send the customer totals the invoice will not have; no SQ number drawn, Q stays draft. The update recalculates (`sales.quote-updated`, tax 31.50, total 381.50), the issue draws SQ-1 and the invoice from Q posts 381.50. Lines that name their category, and a change that leaves the quote's lines as they are (the global dimension slots are not part of a quote line; there are no dimension defaults yet, open question 16), issue unchanged |
| R29 | — | 3 lines of 0.15 at 24% | Tax per line 0.04, tax 0.12, total 0.57 (V3) |
| R30 | Currency USD without any exchange rate | Quote in USD 100.00 at 24% | Accepted (a quote needs no rate): currency USD, net 100.00, tax 24.00, total 124.00 |
| R31 | Draft Q | `sales.update-quote` new lines; same content again; after issue | `sales.quote-updated` with the whole new content and totals; nothing; refused `quote.not-draft` (`quoteId`) |
| R32 | Draft Q, draft Q2 | Simulate `sales.issue-quote` Q; execute; issue Q2; issue Q again | Simulate previews SQ-1 and draws nothing; `sales.quote-issued` SQ-1 revision 1, status sent; Q2 gets SQ-2; refused `quote.not-draft` |
| R33 | Sent Q valid until 30 Nov | `sales.accept-quote` on 20 Nov; on 1 Dec; before the quote date; on a draft | `sales.quote-accepted`; refused `quote.validity-passed` (`acceptedOn`, suggests `sales.revise-quote`); `quote.accepted-before-quote-date` (`acceptedOn`); `quote.not-sent` (`quoteId`) |
| R34 | Sent Q | `sales.decline-quote` on 21 Nov, reason "Too expensive" | `sales.quote-declined`; status declined |
| R35 | Sent Q valid until 30 Nov | `sales.expire-quote` as of 1 Dec; as of 30 Nov; a draft | `sales.quote-expired`; refused `quote.still-valid` (`asOf`); `quote.not-sent` |
| R36 | Q sent as SQ-1 | `sales.revise-quote`, update a line, issue | `sales.quote-revised` revision 2, status draft; the issue draws no number: `sales.quote-issued` SQ-1 revision 2, shown `SQ-1/2`; revising an accepted or a draft quote is refused `quote.not-revisable` |
| R37 | Q accepted (R27 lines) | `sales.post-invoice` customer C, 5 Nov, **no lines**, `quoteId` Q | The CRM defaulter fills the lines, currency and reference from Q; SI-1 has Q's lines and net 350.00, tax 84.00, total 434.00; lines 1200 debit 434.00, 3000 credit 350.00, 2410 credit 84.00; `sales.invoice-posted` carries `quoteId` Q; Q's stream gets `sales.quote-invoiced` (Q, SI-1) and Q's state names SI-1 |
| R38 | Q sent | One plan: `sales.accept-quote`, then `sales.post-invoice` from Q | Simulate shows both steps with SI-1 as a hint and writes nothing; execute commits both |
| R39 | — | Invoice from a draft Q; from Q already invoiced; for customer D; in USD; from an unknown quote | Refused `quote.not-accepted` (`quoteId`, suggests `sales.accept-quote`), `quote.already-invoiced` (`quoteId`), `quote.customer-mismatch` (`customerId`), `quote.currency-mismatch` (`currency`), `quote.not-found` (`quoteId`); no invoice number is drawn |
| R40 | Q accepted | `sales.post-invoice` from Q with lines given (the user edited them) | The given lines win over the quote's (a value entered beats a default); the invoice still links to Q |
| R41 | Any quote commands | Execute | No quote command ever posts a journal entry or draws an SI number (property) |
| R42 | Random lines, tax categories, currencies (EUR, USD) | Quote, accept, invoice from it | The invoice's lines (amount, tax rate, tax) and net, tax and total equal the quote's, to the cent (property) |
| R43 | Q accepted, PostgreSQL | Two `sales.post-invoice` from Q at the same time | Exactly one commits (SI-1); the other is refused `quote.already-invoiced`; no number gap |

## 6. Read surface, screens and MCP

| # | Given | When | Then |
| --- | --- | --- | --- |
| R44 | The modules | Build the catalog | Records `contact` (`crm.contact`), `opportunity` (`crm.opportunity`), `interaction` (`crm.interaction`), `sales-quote` (`sales.quote`); queries `contact.list` (filters `kind`, `companyContactId`), `crm.opportunity-list` (`contactId`, `stage`, `status`, `ownerId`), `crm.interaction-list` (`contactId`, `opportunityId`), `sales.quote-list` (`customerId`, `opportunityId`, `status`); lookups `contact`, `opportunity`, `crm-stage`, `sales-quote` |
| R45 | Contacts, opportunities, interactions, quotes | Run the queries and records | Lists show the rows of the caller's company only, with the fields named in the views; `sales-quote` shows number `SQ-1/2`, status, totals and the invoice number; `crm-stage` lists the current pipeline |
| R46 | — | `GET /views` | Forms `contact.create`, `crm.opportunity` (`crm.create-opportunity`), `crm.interaction` (`crm.log-interaction`), `sales.quote` (`sales.create-quote`, preview **`totals`**: a new preview kind of the form renderer that shows only the totals, here net, tax and total of the simulated `sales.quote-created`, and no journal lines); grids `contact.list` "Contacts", `crm.opportunity-list` "Opportunities" (with the stage column; the board widget is later), `sales.quote-list` "Quotes", each in the navigation. In every form the new record's id (`contactId`, `opportunityId`, `interactionId`, `quoteId`) is a hidden id the client draws once per intent, like `customer.create`'s |
| R47 | Record actions | Open a record | Quote: issue and change (draft), accept and decline (sent), "Create invoice" = `sales.post-invoice` with `quoteId` = the quote and posting date today (accepted, not yet invoiced, and not all-zero: R28e; a UI gate only, `sales.post-invoice` itself is not blocked by it). Opportunity: move, win, lose (open), new quote. Contact: log interaction, new opportunity. Buttons carry the command titles ("Issue quote", "Accept quote", "Move to stage") |
| R48 | — | Generate contracts | Every new command has en and et labels on itself and every field; each is a REST endpoint and an MCP tool; `contact.*`/`crm.*` need `crm.write`, `sales.*-quote` need `sales.post`; `sales.post-invoice` gains the optional `quoteId` |
| R49 | Web app | Fill the quote form | The live simulation shows net, tax and total of the quote while typing; nothing is posted |
| R50 | The real stack (`aspire run`) | As the accountant: contact, opportunity, quote, issue, accept, create invoice | The invoice posts with the quote's total and links to it; the quote shows the invoice number |

## 7. Invariants and edges

| # | Given | When | Then |
| --- | --- | --- | --- |
| R51 | Any CRM or quote command committed | The same command (same command id) again, on its own or as the same plan, in memory and on PostgreSQL | The stored result, marked duplicate: no second SQ or SI number, no second journal entry, event or record version; a retried invoice from a quote is not refused `quote.already-invoiced` (property: idempotent retries) |
| R52 | Contact K | Random updates, party links and unlinks, restores | Versions 1..n without gaps; each saved state carries its version; the state is the last version; no two consecutive versions have the same content; a restore saves the content of the version it names; parties never repeat; no events (property: versioned master data) |
| R53 | Currency JPY (0 decimals) | Quote 3 × 33.5 and 1 × 10.5 at 24%; opportunity 1.5 JPY | Line amounts 101 and 11, tax 24 and 3, total 139 (half away from zero at the currency's precision); refused `opportunity.amount-invalid` (`amount`) |
| R54 | Estonian standard rate 22 % until 30 Jun 2025, 24 % from 1 Jul 2025 | Quote dated 30 Jun 2025, and one dated 1 Jul 2025; the first accepted and invoiced on 5 Nov 2026 | The quotes are taxed at 22 % (total 427.00) and 24 % (434.00); the invoice is taxed at 24 % on its own date (434.00) and the quote keeps 427.00 (open question 6) |
| R55 | Q accepted, November closed | `sales.post-invoice` from Q on 5 Nov; then on 1 Dec; quote commands in November | Refused `period.closed`, no number, Q not invoiced; the December invoice commits and Q names SI-1; quote commands are not stopped by the closed period (they post nothing) |
| R56 | Q sent | One plan: `sales.post-invoice` from Q, then `sales.accept-quote` | Refused `quote.not-accepted` (`quoteId`): the order of steps matters; nothing commits |
| R57 | — | A lost opportunity moved, won or updated; an accepted quote expired; a draft declined; two contacts with the same name; the same id linked as customer and as vendor | Refused `opportunity.closed` until reopened; refused `quote.not-sent` twice; both contacts kept (no duplicate detection); two links, unlinking the vendor keeps the customer |

## Not in this slice

Email sync and the email agent logging interactions automatically, campaigns and marketing; a
board widget for opportunities (the list groups by stage column only); quote PDF and sending by
email (documents stream, #83/#90 — the quote becomes final at `sales.issue-quote`, the renderer
hooks onto `sales.quote-issued` later); carrying attachments from quote to invoice (#94 builds
attachments; #72's "keeps attachments" stays open); quotes that become projects (projects come in
the services step); quotes to a contact that is not yet a customer; scheduled expiry of quotes
(the scheduler, #38, can later run `sales.expire-quote` for every sent quote past its date);
blocking contacts; personal-data encryption of person contacts (the per-person key is platform
work); duplicate detection; re-invoicing a quote after its invoice was credited.

## Open questions (decided here; Villem may change them)

1. **A new module, quotes included.** CRM is its own module `crm` rather than part of Sales, so the
   Sales module stays as it is and its tests do not change; quotes live in it because they link to
   opportunities and contacts, but keep the design doc's `sales.*` names. Sales learns only one
   optional field: `quoteId` on `sales.post-invoice` and `sales.invoice-posted`. The CRM module
   checks and links it with the existing hooks: a defaulter (fills lines, currency and reference
   from the quote), a validator (R39) and a contributor (emits `sales.quote-invoiced` into the
   quote's stream). Adding a module requires one line in the architecture test's list of core
   assemblies, an existing test file (needs `villem-approved`).
2. **Accepting proposes, does not post.** `sales.accept-quote` only records the acceptance. The
   proposal is `sales.post-invoice` with `quoteId` (the "Create invoice" record action, or an
   agent's plan, possibly together with the accept in one plan, R38). A separate accept lets a
   company accept today and invoice when the work is done.
3. **Vendor links are unchecked.** `contact.link-party` checks customers; a vendor id is accepted
   as given because vendors are being built in parallel (#66). The purchases module should add a
   validator on `contact.link-party` for kind `vendor` once vendors exist (follow-up issue).
4. **The default pipeline is a constant until a company defines its own** (`CrmDefaults.Pipeline`,
   English names, as English is the base language). Removing a stage that opportunities are in is
   allowed (R12): checking would need a projection of opportunities per stage, and the list shows
   such opportunities under their old code.
5. **Quote numbers at issue, not at creation.** Drafts have no number (design doc: drafts show the
   next number only as a hint). SQ need not be gapless, but the kernel's series is gapless anyway.
6. **A quote needs no exchange rate** (R30): it has no base-currency amounts. Tax is calculated for
   the quote date; an invoice posted after a rate change gets the new rate, so its totals then
   differ (R42 holds the rates fixed).
7. **Closing dates and times are given by the caller** (`closedOn`, `acceptedOn`, `asOf`,
   `occurredAt`, `completedAt`): handlers have no clock (design rule 2). The UI prefills today.
8. **Owner is a principal id**, defaulting to the person the command is for (`OnBehalfOf` of an
   agent, else the actor). There is no principal lookup in forms yet; the field is plain text.
9. **Lose needs a reason, win does not** (a won deal's reason is useful but optional).
10. **Quotes preview totals, not journal lines.** The form renderer's preview knew only `journal-lines`; a quote has
    none, so views get a second preview kind, `totals`, that shows the view's totals alone. Not a new widget: the same
    totals block, without the journal table.
11. **A quote's customer must exist.** Prospects are contacts; turning a contact into a customer is
    `customer.create` followed by `contact.link-party`.
12. **Quotes are not checked against periods or fiscal years** (R54, R55). A quote posts nothing, so its
    dates may lie in a closed period or before the first fiscal year; only the invoice it becomes is
    checked. The alternative (refuse quote dates in closed periods) would block re-quoting old work for no
    ledger reason.
13. **The defaulter does not fill the invoice's supply date** (R54). The invoice's tax date is its own
    supply or posting date, as for any invoice; carrying the quote date over would back-date the tax point
    to before the work was done.
14. **Quote lines check the sales account when they are built and again at issue; acceptance does not** (#230, R28a–b).
    The check is the invoice's own lookup (`PostingSetup.SalesAccount`, read-only) with the invoice's codes on the same
    field (`lines[i].productGroup`), so an agent sees the same error on a quote as on the invoice it would become. At
    issue the field points into the quote's lines too (the command has no lines, but the path names the line to fix).
    A gap in the setup that appears after issue is not checked at accept, and "Create invoice" stays offered for it:
    the invoice's refusal names the fix (`posting.set-general-setup`), and once fixed the quote can be invoiced, so
    hiding the action would hide the reason. In code the quote and the invoice share one line check
    (`SalesLineChecks.Check` in the sales module: sales account, tax category, tax, dimensions), and issue runs all of
    it again on the lines the invoice would get, not only the sales account, so a tax or dimension change since the
    draft is caught too (implementer, 2 Dec 2026).
15. **An all-zero quote is refused at issue with its own code, `quote.nothing-to-invoice`** (#230, R28c), not the
    invoice's `invoice.nothing-to-post`: a quote never posts (R41), so "nothing to post" would be wrong on it; every
    quote refusal is `quote.*`; and the fix is on the quote (`sales.update-quote`). Field `lines` and rule
    `amount-not-zero` are the invoice's. Drafts may be all-zero (prices are often filled in last), so create and update
    accept them. "Create invoice" is hidden only for a quote that can never be invoiced (all-zero, stored before this
    rule, R28e), through the record action's existing `when`/`unless` conditions on record fields: the quote record
    gains a hidden field `notInvoiceable` (`invoiced` or `nothing-to-invoice`, else empty), which replaces `invoiceNo`
    as the action's `unless` (implementer, 2 Dec 2026).
16. **Issue refuses a draft whose lines are out of date** (#230 review, R28g): issue recalculates the lines exactly
    as the invoice would (category default, rate, tax for the quote date) and refuses `quote.lines-outdated` (`lines`,
    rule `lines-current`, suggests `sales.update-quote`) when the result differs from the stored lines, drawing no
    number. Refusing rather than silently recalculating keeps the rule that issue makes the draft final as it was
    seen; the update shows the new totals first. Dimension defaults do not exist yet (no command sets one) and a quote
    line keeps its dimensions as given, so the "dimension" variant of R28g is a change that must *not* refuse (the
    global dimension slots); when dimension defaults arrive, a quote line resolving one becomes part of this check.
