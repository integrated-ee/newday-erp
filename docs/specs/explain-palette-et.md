# Explain every line, one language per screen, a palette that finds and offers the right things

**Goal.** Four findings of the exploratory QA of 10 Nov 2026, fixed together because they meet in the same
places (the explain panel, refusals, the command palette):

- **#241** explain answers "why this account, why this amount" for every line of every posting, not only VAT lines;
- **#242** an Estonian user sees refusals, next steps and explain facts in Estonian, with Estonian dates and numbers;
- **#243** the palette finds "arve" and lists each form once;
- **#244** the palette, record actions and next-step buttons offer only what the user may run, and a missing
  permission is explained in plain words.

**Status.** Draft by the test author from the orchestrator's decisions (10 Nov 2026, logged on #194); Villem
reviews afterwards and changes become follow-up issues.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then**
events, facts, screen text or a typed error (`code`, field). Company EE with the Estonian pack, customer C
(Acme OÜ, DOMESTIC, 14 days), vendor V (Kontoritarbed OÜ, DOMESTIC, 14 days), amounts in EUR unless stated.
SI-1 = slice-1 V1 (3 × 100.00 + 1 × 50.00 SERVICES at 24 %, 5 Nov). SI-2 = the QA invoice: line 1 SERVICES
3 × 100.00 at STANDARD, line 2 GOODS 1 × 50.00 at STANDARD, line 3 GOODS 1 × 21.00 at REDUCED-9, 5 Nov
(revenue 3000 credit 371.00 in one line, receivables 1200 debit 456.89). PI-1 = purchases P21 (2 × 150.00 to
4000 and 1 × 40.00 to 4100, document date 3 Nov, posted 5 Nov).

## Decisions

1. **Facts are module data with a source.** Every fact a module states about a line has a source stream (the
   record the value comes from). The existing facts without one get it: `tax.treatment` → the tax category,
   `tax.date` → the document, `settlement.realized` → the settlement.
2. **New fact codes** (stable, owned as below, values invariant-culture text):

   | Code | On | Value | Source |
   | --- | --- | --- | --- |
   | `posting.source-line` | revenue / expense line; one fact per document line posted into it, in line order | the line's net amount in the document currency, at its precision (`300.00`) | the document's stream |
   | `posting.setup` | sales revenue line; one per distinct product posting group, in order of first appearance | `{business group} × {product group}` (`DOMESTIC × SERVICES`) | the general posting setup row (`FinanceStreams.GeneralPostingSetup`) |
   | `posting.party-group` | receivables / payables line of a document | the customer or vendor posting group at posting (`DOMESTIC`) | the posting group's stream |
   | `document.due-date` | receivables / payables line of an invoice | `yyyy-MM-dd` | the document's stream |
   | `document.payment-terms` | same, only when the due date came from the party's payment terms | whole days (`14`) | the document's stream |
   | `document.currency`, `document.exchange-rate` | every line of a document or payment in a currency other than the base currency | `USD`; base currency per unit (`0.92`) | the document's stream; the currency's stream |
   | `payment.no`, `payment.direction` (`received`/`made`), `payment.amount` | both lines of a payment entry | `PR-1`; direction; amount in the payment currency | the payment's stream |
   | `party.name` | the control line of a payment entry | the party's name at recording | the payment's stream |
   | `payment.applied-to` | the control line of a payment entry; one per item the command applied | the item's document number | the open item's stream |
   | `reversal.of` | every line of a reversing entry (payment reversal, settlement unapplication) | the reversed payment's number or the settlement's id | the reversed stream |

   Finance owns `posting.*`, `document.*` and `reversal.*` (`PostingLineFacts`), payments owns `payment.*`
   (`PaymentLineFacts`). Values that existed at posting are taken from what was posted (the posted event or the
   document's state), never from today's master data: a later change of the customer's group or terms does not
   change an old invoice's explanation. A posted document from before this change that lacks a value leaves that
   fact out (as party snapshots do); it is never derived from today's data.
3. **No empty explanation.** Every line of every entry that sales, purchasing and payments post gets at least one
   fact. The panel's empty case (lines of kernel built-ins, a module without an explainer) reads *No further
   details for this line.* / *Selle rea kohta rohkem üksikasju pole.*
4. **Amounts read as debit or credit.** The explain panel shows a line's amount as *Debit 456.89 EUR* or *Credit
   371.00 EUR* (*Deebet* / *Kreedit*), never as a signed number. A balance keeps its sign (a balance is not a line).
5. **Errors carry named arguments.** `TypedError` gains `args`: a map of argument name to invariant text (dates
   `yyyy-MM-dd`, decimals with a dot, contract names, scope names), serialised as `args` on every surface (REST,
   MCP, command results). The server's `message` stays English, for logs and agents.
6. **One catalogue of server texts, generated with the UI metadata.** `contracts/ui-metadata.json` (and
   `GET /contracts`) gains `messages`:
   ```json
   "messages": {
     "errors": { "period.not-open": { "message": { "en": "…{date:date}…", "et": "…" }, "nextStep": { "en": "…", "et": "…" } } },
     "facts":  { "tax.rate": { "label": { "en": "Tax rate (%)", "et": "Maksumäär (%)" }, "kind": "number" } },
     "values": { "tax.treatment": { "normal": { "en": "Normal", "et": "Tavaline" } } },
     "scopes": { "setup.admin": { "en": "Company setup", "et": "Ettevõtte seadistus" } }
   }
   ```
   Texts are written once, next to the code they belong to, in C#, and generated (design rule 5); no screen keeps
   its own copy. Placeholders are `{name}` or `{name:kind}` with kind `date`, `number`, `amount`, `command` (the
   command's label) or `scope` (the scope's label); the en and et texts of one entry use the same placeholders.
   A part in square brackets is optional: it is shown only when the error has every argument it names
   (`Account[ {account}] does not exist.`, `…[, or use {firstOpen:date}, the first open date after it].`); no nesting,
   every optional part names at least one placeholder, and every language has the same optional parts in the same
   order, each with the same placeholders (review of #272).
   Fact kinds are `text`, `date`, `number`, `amount`, `enum` (value looked up in `values`).
   An error entry may have `args` (22 Dec 2026, #89): the words of an argument's fixed values,
   `"args": { "column": { "prior": { "en": "prior", "et": "eelmisel aastal" } } }`, shown where the message names it as
   `{column}`.
7. **The web app localizes by code.** Message: the entry's text in the UI language, else in English, filled
   from `args` and formatted like the rest of the screen (Estonian `01.01.2027`, `1 234,50`); when the error has no
   entry, or lacks an argument the text names, the server's message is shown (never a raw `{date}`). Next step:
   the entry's `nextStep` the same way. Fact labels: the catalogue's label, else the fact's own label; values
   formatted by kind. Event names on the result page use the event's label.

   *Amended after the review of #272 (orchestrator, 30 Nov 2026).* The trade-off between one text per language and
   the specific English the server writes:
   - **Arguments for the frequent refusals.** `account.not-found` (`account`), `setup.missing-posting-setup`
     (`businessGroup`, `productGroup`), `setup.missing-account` (`setup`: the posting group, general setup row or
     tax category), `currency.not-found` (`currency`), `currency.no-rate` (`currency`, `date`), the document-number
     refusals (`invoice.not-found`, `purchase-invoice.not-found`, `payment.not-found`,
     `settlement.document-not-found`: `no`; the duplicate vendor documents: `vendorNo`, `no`) and the period
     refusals (`firstOpen`, the first open date after the refused one, when there is one; `from`/`to` on
     `period.already-closed`, `date` on `period.not-found`) carry their values, so both languages name them.
   - **The catalogue text is shown in every language, English included.** The server's `message` is technical
     (ids, "token", "scope") and stays for logs and agents; a screen shows it only when the code has no entry or the
     error lacks an argument the text needs. The frequent refusals above carry their values, so the catalogue text
     stays specific; a refusal of a code without arguments reads in general words. A catalogue `nextStep` wins over
     the suggestion's `reason` in every language; English falls back to the reason only when there is none.
     (A first amendment let English show the server's wording for argument-less texts; withdrawn in the re-review
     of #272, 30 Nov 2026.)
   - **No English next step on a non-English screen.** Every code raised with a suggestion has a `nextStep` in every
     language (a test finds the raise sites in the source). Should one still be missing, or lack an argument, the
     screen says *Soovitatud toiming: {command label}.* instead of the English reason.
7a. **Every command and event has a name a person reads (#1022, 23 Dec 2026).** A history, an approval, a notice and a
   result name commands and events that no form or tool offers: the internal ones and the kernel's own (`period.open`,
   `person-data.erased`). Each carries its labels on its C# record like the others, and the UI metadata has them in
   `messages.commands` and `messages.events`, name to label, the shape of `messages.scopes`. Only the label is there: no
   schema, no fields, no scopes, so nothing offers such a command. A preview feature's command is not among them: a tenant
   that does not have the feature sees its contract name. The labels of the fields inside are decision 7b.
7b. **The members of events and the fields of records are named like those of commands (#947, 23 Dec 2026).** An approval
   shows every member of what a request will write and a history every changed field, so each has its labels on the C#
   record, in the words the commands and the record pages already use (*Kande kuupäev*, *Maksukategooria*, *Kokku
   põhivaluutas*). The events of finance, sales, purchasing, inventory and manufacturing have them, save a few members that only the
   system reads and no existing word fits (a position in a list, a fingerprint); the other modules' events follow, and
   the kernel's own. Of those, the members whose English word has more than one Estonian one (a rate, a due date, a name, a channel)
   have their labels already. Until then a test holds the list of the members that still lack one, by event and name; it may only
   get shorter.
7c. **A record that is no kind of its own has a name too (#1027, 23 Dec 2026).** An approval shows every record that the
   request saves. A kind of record (a customer, an item) has its label in the UI metadata's `records`. The others, such as
   the company details, the logo, a setup, an index or an internal row, had only their stream category
   (`finance.company-details`). Each carries its English and Estonian label on its C# state type, the one given to
   `Record<TState>(category)` or `InternalRecord<TState>(category)`, and the UI metadata has them in `messages.records`,
   category to label. Nothing else of such a record is there, so it gets no page, list or link.
   A kind of record has both labels on the view its page reads, in the words of its page and menu: *Item* / *Kaup*, not
   "Item view" (#1048).
8. **Palette synonyms are metadata.** Commands and views carry `keywords` per language (generated for commands
   from the C# record, shipped in the view JSON for views). Matching stays case- and diacritic-insensitive and
   word-prefix based (no infix or typo matching in this change, see open questions; extended by 8a).
8a. **Inside words and one typo, ranked after prefixes (#243 follow-up, 9 Dec 2026).** A query word also matches
   - *inside* a word when it has at least 3 letters (`arve` finds *Müügiarved*, `maks` finds *Käibemaksumäär*);
   - *with one typo* when it has at least 5 letters: one letter wrong, missing, extra, or two neighbouring letters
     swapped (Damerau–Levenshtein distance 1, optimal string alignment) against some beginning of a word, the
     whole word included (`inovice` finds *invoice*, `inovi` and `invoce` find *Invoices*).
   Matching stays per query word: every query word must match some word of the item, where the item's words are
   those of its label and keywords in both languages, its id and its detail (`sales.post-invoice`). Ranking, ties
   keeping input order: (1) the current-locale label starts with the whole query; (2) every query word is a prefix
   of a word of the current-locale label or keywords; (3) every query word is a prefix of any of the item's words;
   (4) every query word matches by prefix or inside a word; (5) some query word needs a typo. Shorter words never
   match inside (`ar` does not find *Müügiarve*) and words under 5 letters are never corrected, so a short query
   stays precise. Because a beginning of a word may be one letter shorter or longer than the query word, a query
   word of 5+ letters also reaches, in tier 5, every word sharing its first letters but the last (`invoc` reaches
   every `invo…`); this is intended. Palette ranking is UI search convenience, not a business decision rule, so it
   has no decision-rule slot (#549).
9. **Each form once.** A command that has a form view (`view.kind = form`, `view.command = name`) is listed in the
   palette only as that view, which also matches the command's labels and keywords. The widget catalog is
   listed only in development builds.
10. **Offer only what the user may run.** A command is offered (palette entry, form view entry, record action,
    next-step button, list *New* button) only when it is in the catalogue and the user's scopes cover the scopes
    the metadata lists for it; a command without listed scopes is offered (the server still decides). When the
    metadata lists scopes for its commands, a command it lists none for is one no scope covers (only the platform
    runs it, e.g. the render worker's `documents.record-rendering`; the server refuses it with
    `auth.unknown-command`) and is not offered (merge of #260, 30 Nov 2026). Superseded by slice-4/internal-commands
    IC7: such commands are internal now and absent from the metadata, so this second rule is dropped.
11. **Plain-word refusal for a missing permission.** `auth.missing-scope` carries `args.command` and
    `args.scope`; its texts name the action and the permission by label and say who can grant it, e.g. *You do not
    have permission to Create G/L account (Company setup). Ask an administrator of this company to give it to
    you.* / *Sul pole õigust toimingule Loo pearaamatukonto (Ettevõtte seadistus). Palu seda selle ettevõtte
    administraatorilt.* The words "token" and "scope" appear in neither language.
12. **A suggested next step is a command people can run.** Every suggestion names a command on the surfaces
    (in the contracts). `period.not-open` and `period.not-found` suggest `company.open-fiscal-year` (the catalog's
    period opener, which payments asks for too) with `args.date`; `period.closed`
   carries `args.date`, `args.from` and `args.to` (the closed period). The mock API imitates these args.

## 1. Explain every line (#241)

| # | Given | When | Then |
| --- | --- | --- | --- |
| E1 | SI-2 posted | Explain SI-2's 3000 line | Facts, in this order: `posting.source-line` 300.00, 50.00, 21.00 (source SI-2's stream), then `posting.setup` `DOMESTIC × SERVICES` (source setup row DOMESTIC/SERVICES), `DOMESTIC × GOODS` (row DOMESTIC/GOODS). The source-line amounts sum to the line's 371.00 |
| E2 | SI-1 posted | Explain SI-1's 1200 line | The five `party.*` facts (party-snapshot S13), then `posting.party-group` DOMESTIC (source the customer posting group DOMESTIC), `document.due-date` 2026-11-19, `document.payment-terms` 14 (source SI-1) |
| E3 | SI-1 posted, then C changed to group EU and 30 days | Explain SI-1 | Still DOMESTIC, 14 and 2026-11-19; the revenue line still cites `DOMESTIC × SERVICES` |
| E4 | — | Post an invoice to C with due date 30 Nov given; explain its 1200 line | `document.due-date` 2026-11-30 and no `document.payment-terms` |
| E5 | SI-2 posted and credited (SC-1) | Explain SC-1 | 3000 (debit) has the same source lines and setups, sourced to SC-1; 1200 has `posting.party-group` and no due date or terms |
| E6 | USD at 0.92 from 1 Nov | Post SI-1 in USD; explain it | Every line has `document.currency` USD (source the invoice) and `document.exchange-rate` 0.92 (source the USD currency stream); the source lines are in USD (300.00, 50.00) |
| E7 | PI-1 posted | Explain PI-1 | 4000: `posting.source-line` 300.00; 4100: 40.00 (source PI-1); no `posting.setup` (the account was chosen on the line); 2100: `party.*`, `posting.party-group` DOMESTIC (source the vendor posting group), `document.due-date` 2026-11-17, `document.payment-terms` 14 |
| E8 | PI-1 credited (PC-1) | Explain PC-1 | Expense lines cite their source lines sourced to PC-1; 2100 has `posting.party-group` |
| E9 | SI-1 posted | `payment.record-received` 434.00 from C applying SI-1 (PR-1); explain PR-1's entry | Both lines: `payment.no` PR-1, `payment.direction` received, `payment.amount` 434.00 (source PR-1's stream). 1200 also `party.name` Acme OÜ (source PR-1) and `payment.applied-to` SI-1 (source the open item SI-1) |
| E10 | A purchase invoice of V | `payment.record-made` applying it (PM-1) | As E9 with direction made, on 2100 |
| E11 | PR-1 recorded | `payment.reverse` PR-1 | Every line of the reversing entry has `reversal.of` PR-1 (source PR-1's stream) |
| E12 | A USD settlement with a realised difference | `settlement.unapply` | Every line of the reversing exchange entry has `reversal.of` = the settlement id (source the settlement's stream) |
| E13 | SI-1 posted; a USD settlement | Explain the VAT line and the exchange line | Facts as before, now every one with a source: `tax.treatment` → the tax category, `tax.date` → SI-1, `settlement.realized` → the settlement |
| E14 | Random sequences of sales invoices (random product groups and tax categories, EUR and USD), credit memos, purchase invoices, payments received and made, applications, unapplications and reversals | Explain every entry | Every line has at least one fact; every fact has a source; on each EUR document's revenue or expense line, the `posting.source-line` amounts sum to the line's amount (in absolute value) |
| E15 | The explain panel | Drill into SI-2's 3000 line; a line without facts | The line reads *Credit 371.00 EUR* (*Kreedit 371,00 EUR*), no "−371.00"; the empty case reads *No further details for this line.* |
| E34 | The host with the demo company; SI-2 posted to C (DOMESTIC, 14 days) | The MCP `explain` tool, `kind: line`, on SI-2's 3000 line and on its 1200 line | 3000: `posting.source-line` 300.00, 50.00, 21.00 (source SI-2's stream), then `posting.setup` `DOMESTIC × SERVICES`, `DOMESTIC × GOODS` (source the two general posting setup rows). 1200: the `party.*` facts (source SI-2), then `posting.party-group` DOMESTIC (source the customer posting group), `document.due-date` 2026-11-19, `document.payment-terms` 14 (source SI-2). Every fact has its English label (`Document line`, `Posting setup`, `Posting group`, `Due date`, `Payment terms (days)`) and a source |
| E35 | As E34 | `POST /explain` (REST) on the same two lines as the same accountant | The same facts as E34 over MCP, in the same order: equal code, label, value and source on every fact (API/MCP parity) |
| E39 | The shipped contracts | A new member of an event without an English or an Estonian label written on its record | Guard: refused, with the event and the member. The members that had none before stand by name in the test's list; a labelled one must leave it, and the list never holds more than the test's fixed number, so nothing new hides behind an old gap. The kernel's own events are in it too; finance, sales and purchasing have none left, inventory and manufacturing only what decision 7b names. `sales.invoice-posted` names its `dueDate` *Maksetähtaeg*, `purchase.invoice-posted` the `base` of a tax line *Maksustatav summa* |
| E40 | The shipped contracts | — | Guard: every field of a record page that is not hidden has an Estonian label, so the history names it. Only the fields of the record itself are checked, not the members inside a field (the columns of a list, the parts of an address) |
| E36 | The host with the demo company; PI-1 posted from V (DOMESTIC, 14 days) | The MCP `explain` tool and `POST /explain` on PI-1's 4000 line and on its 2100 line | 4000: `posting.source-line` 300.00 (source PI-1), no `posting.setup`; 2100: the `party.*` facts (source PI-1), then `posting.party-group` DOMESTIC (source the vendor posting group), `document.due-date` 2026-11-17, `document.payment-terms` 14 (source PI-1); every fact with its English label and a source. REST and MCP answer the same facts |

E34–E36 (#241, 9 Dec 2026): E1–E15 prove the facts in the kernel and the panel; these prove that an agent and an
outside app get the same facts over MCP and REST as the screen does. The texts are the ones the catalogue already
carries (`PostingLineFacts`): *Document line* / *Dokumendi rida*, *Posting setup* / *Konteerimise seadistus*,
*Posting group* / *Konteerimisgrupp*, *Due date* / *Maksetähtaeg*, *Payment terms (days)* / *Maksetingimus
(päevades)* (*Currency* and *Exchange rate* of a foreign-currency document are proven in the kernel by E6). Parity
covers facts built from company master data and posted documents; untrusted text is redacted on MCP
(agent-redaction decision 1), so a line's free-text description may differ between the surfaces. The wire keeps the signed amount (debit
positive, as every explain amount); only the panel shows Debit / Credit (decision 4).

## 2. One language per screen (#242)

| # | Given | When | Then |
| --- | --- | --- | --- |
| E16 | No fiscal year 2027 | Post an invoice dated 2027-01-01 | `period.not-open` with `args.date` = `2027-01-01` and a suggestion of `company.open-fiscal-year`; the message stays English |
| E17 | The shipped modules | Generate the contracts | `messages` has, for every error code and every fact code the shipped code declares (`*Errors`, `*ErrorCodes`, `*Facts` classes), an en and an et text; the en and et texts of an entry use the same placeholders, of known kinds; `values` covers every `tax.treatment` and `payment.direction` value; every scope a command lists has an en and et label; every event has an et label |
| E18 | UI in Estonian | A refusal `period.not-open` with `args.date` 2027-01-01 and its suggestion | The message and *Järgmine samm* are the catalogue's Estonian texts with *01.01.2027*; no English text and no ISO date on screen. A code without an Estonian text shows the English one; a code without an entry or an argument shows the server message |
| E19 | UI in Estonian | Explain a VAT line and a revenue line | Fact labels are the catalogue's Estonian labels; `tax.treatment` normal reads *Tavaline*; dates read dd.mm.yyyy and amounts 300,00 |
| E20 | UI in Estonian | Home with nothing waiting; a simulated number; explain of a missing target | *Sind ei oota praegu midagi.*; *eelvaade; number võetakse kinnitamisel*; *Selgitust ei leitud: sellist kirjet pole.* |
| E21 | UI in Estonian | Post an invoice | The result lists its events by their Estonian labels, not `sales.invoice-posted` |
| E37 | The shipped distribution | — | Guard: every registered command and event, the kernel's own and the internal ones included, has an Estonian label on its record (the English one is written there or comes from the record's name). The failure names each without one. An exception, for one nobody can meet in a history, an approval or a notice, stands in the test's list with its reason; there is none today |
| E38 | The shipped contracts | UI in Estonian: the history of a fiscal year names `period.open`, a result names `period.opened` | *Ava periood*, *Periood avatud*. The UI metadata has both labels of every registered command and event, in its entry or in `messages.commands` / `messages.events`, never in both; `period.open` and `vat.record-filing-result` are still in no command list. A name the server does not know is shown as it is |
| E41 | The shipped distribution | — | Guard: every record category, internal ones too, that no kind of record describes has an English and an Estonian label written on its state type, and the UI metadata has both in `messages.records`; a category that a kind of record describes is not there. The failure names each without one. An exception, for a record nobody can meet in an approval, stands in the test's list with its reason; there is none today |
| E42 | A request that sets the company's details, one that sets its logo and one that archives it | Its approval page in Estonian | The effect names *Ettevõtte andmed*, *Ettevõtte logo*, *Ettevõtte arhiivi olek*, also in the table of what changed since. A category the server does not name is shown as it is |
| E43 | The shipped distribution | — | Guard: every kind of record has an English and an Estonian label written on its view type. The failure names each without one. A partner module's kind has its labels in the module's manifest |

## 3. The palette (#243)

| # | Given | When | Then |
| --- | --- | --- | --- |
| E22 | The real contracts, an admin | Search `arve`, `ARVE`, `uus arve` (UI et and en) | Finds sales invoice and purchase invoice entries; `uus arve` ranks the sales invoice first. `käibemaks` / `kaibemaks` finds the tax category and tax rate commands |
| E23 | Form views for `customer.create`, `customer.update`, `sales.post-invoice`, `sales.post-credit-memo` | Open the palette | Each of those appears once, as its view (no *Command · Create customer* next to *View · New customer*); the view also matches its command's labels and keywords; every entry id is unique |
| E24 | A production build | Search `widget` | No widget catalog entry; in development it is listed |
| E29 | Views *Müügiarved* / *Sales invoices*, *Ostuarved* / *Purchase invoices* and *Müügi kreeditarved* / *Sales credit memos* (grid, no keywords), the real contracts, an admin | Search `arve` (UI et) | All three lists are found, after every entry that has a word starting with `arve` (the sales and purchase invoice entries); `kreeditarve` finds the credit memo list |
| E30 | Items *Customers* and *Create customer* | Search `ustomer` | Both are found (inside the word); `customer` still ranks the *Customers* view first; `us` finds neither (too short to match inside a word) |
| E31 | The real contracts, an admin | Search `inovice`, `invocie`, `invoce`, `invoicce` (UI en) | Each finds the sales invoice entry (one swapped, missing or extra letter) |
| E32 | Items *Invoices* and *Invoice archive*, an item *Inventory* | Search `invoic`, then `invoce` | `invoic` finds the two invoice items and not *Inventory*; `invoce` finds the invoice items (a typo) and not *Inventory* (two edits away) |
| E33 | An item whose word matches by prefix and another reached only by a typo | Search a query that does both, e.g. `sales` against *Saldes* (one extra letter) and *Sales*, in that input order | The prefix match ranks first, the typo match after it; a 4-letter query word is never corrected: `sael` (one swap from `sale`) finds nothing |

## 4. Offer only what the user may run (#244)

| # | Given | When | Then |
| --- | --- | --- | --- |
| E25 | `accountant@dev` (no `setup.admin`) | Open the palette | No `account.create`, `company.create`, `tax.set-rate`, `period.reopen`; no form view of such a command; `sales.post-invoice` is there. `admin@dev` sees them |
| E26 | The accountant | A refusal suggesting `currency.create` or `period.reopen`; a record action whose command needs `setup.admin` | The next step's text is shown without a button; the action is not offered |
| E27 | The accountant runs `account.create` (e.g. through the API) | The refusal is shown | `auth.missing-scope` with `args.command` account.create and `args.scope` setup.admin, shown as *You do not have permission to Create G/L account (Company setup). Ask an administrator of this company to give it to you.* and in Estonian alike; never "token" or "scope" |
| E28 | — | Any refusal with a suggestion (E16) | The suggested command is one of the contracts' commands |

## 5. Next-step coverage at run time (#281)

Decision 7's source scan (`NextStepCoverageTests`) only sees `new TypedError(X.Errors.Y, …, suggestion)` written out.
It misses a code passed through a helper or variable, a string-literal code, a constant in a class not named
`*Errors`/`*ErrorCodes`, a named or fully qualified first argument, and a suggestion added to an error built without
one. The runtime complement checks refusals by the code they carry:

- **Every property run checks it.** `KernelProperties.Check` (Kernel.Testing) fails when a simulated or executed plan
  has a refusal with a suggestion whose code has no `nextStep` in every language of the catalogue. Every module's
  property suite enforces it without change.
- **The catalogue is read the generator's way** (`NextStepCatalog`): public literal string constants of public static
  classes, a next step counting only on a constant that also has a message text (the generator leaves the others
  out), fact codes excluded, from the kernel, the installed modules' assemblies, their command and event assemblies
  and the assemblies they reference that can declare texts. The languages are English plus every language a text is
  declared in.
- **A random run over the shipped distribution** builds every shipped command record from small value pools and
  collects all refusals with suggestions; each needs an en and et next step and a suggested command on the surfaces
  (E28).

| # | Given | When | Then |
| --- | --- | --- | --- |
| N1 | A module refusing with a suggestion, its code passed through a helper; the code has texts but no next step | A property run | It fails naming `<code> (suggests <command>): no next step in en, et` |
| N2 | The same with a string-literal code that no constant declares | A property run | It fails naming the code, missing en and et |
| N3 | A code with only an English next step, raised with a named first argument | A property run | It fails naming only `et` as missing |
| N4 | An error built without a suggestion, which a helper re-creates with one | A property run | It fails naming the code |
| N5 | A code with en and et next steps in a class named neither `*Errors` nor `*ErrorCodes`, raised through a helper | A property run | It passes |
| N6 | A refusal without a suggestion, its code without any text | A property run | It passes (only suggestions need a next step) |
| N7 | A constant with next steps but no message text | A property run raising its code with a suggestion | It fails: the generator does not put that next step in the catalogue |
| N8 | The shipped distribution | The runtime catalogue is read | Its languages are the metadata's `languages` and its codes with next steps (and their languages) are exactly those of `contracts/ui-metadata.json` |
| N9 | The shipped distribution with a company on the Estonian pack and a customer | Random sequences of every shipped command, from a fixed seed (`NEWDAY_N9_SEED` overrides it) | Every refusal with a suggestion has an en and et next step and suggests a surfaced command; no plan throws; the run sees at least 15 such codes in 8 areas |
| N11 | A command whose sync reactor issues a follow-up that is refused with a suggestion, its code without texts | A property run | It fails naming the follow-up's code |
| N10 | The shipped command records | The random run's generator builds them | At least 90% of the shipped commands can be built |

Not covered: refusals raised outside the kernel (the host's access checks, document hosting), which no kernel run sees;
the source scan still covers their literal raise sites.

## Not in this change

- Records by number or name in the palette (#122). (Typo tolerance and infix matching: decision 8a, E29–E33.)
- Localizing free text the server builds from data (journal line descriptions stay in the company's language).
- Showing an explanation's facts of a parallel ledger.

## Open questions, answered (orchestrator, 10 Nov 2026, logged on #194)

1. **Infix matching.** A follow-up; this change keeps word-prefix matching and the existing test that `ustomer`
   finds nothing. Compound words are found through keywords (`arve`, `käibemaks`).
   Done in the follow-up (#243, 9 Dec 2026): decision 8a and E29–E33.
2. **Composite fact values.** `settlement.item` keeps its combined value (`SI-1: 100.00 USD, 92.00 EUR`) for now.
3. **Where texts live.** As C# attributes on each code constant: `[Text("en", …), Text("et", …)]` for the message
   or label, `[NextStep(…)]` for an error's next step, `[FactKind(…)]` and `[FactValue(…)]` for facts, `[Keywords(…)]`
   on command records (ADR 0016). The contract generator collects them into `messages` of the UI metadata; no screen keeps a
   second copy. Scope labels live on the scope catalog's definitions and reach the metadata with the command scopes.
4. **Posted documents keep posting group and payment terms** as optional members of the posted events
   (`postingGroup`, `paymentTermsDays` on `sales.invoice-posted` and `purchase.invoice-posted`, `postingGroup` on the
   credit memos), like the party snapshot. A document posted before has none and shows no such facts.
5. **`period.not-open`** suggests `company.open-fiscal-year` in every case. The kernel suggests the command a module
   names with `IModuleBuilder.PeriodOpener<TCommand>()` (finance names its fiscal year), else its own `period.open`.
6. **Next-step coverage at run time (#281, test author, 2 Dec 2026).** A new section 5 rather than a new spec file:
   it amends decision 7's test, not the behaviour. The runtime catalogue mirrors the generator by reflection in
   Kernel.Testing (which cannot reference the contract generator); N8 pins it to the generated catalogue so the two
   cannot drift. A next step whose required placeholder the refusal's `args` lack is not checked: decision 7 lets the
   screen fall back to *Soovitatud toiming: …* then.
