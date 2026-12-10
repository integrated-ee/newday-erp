# Recurring journals in the web — list, record, create and change forms with debit and credit, Post now

**Goal.** An accountant keeps the month's fixed entries (rent, depreciation, insurance, loan interest) as recurring
journal templates and works with them from the web as with general journals (#363): a list in the Finance navigation
next to *General journals*, a record that shows the template's lines with *Debit* and *Credit*, a create form and a
change form that reuse the general journal's Debit/Credit grid, and a **Post now** action that shows the simulated
journal before it posts. *Edit* opens the template **as it is** (the class of #352): every line, account, amount,
description and dimension, so *Add line* adds to the lines and an unchanged save changes nothing. Today the commands
exist (`journal.create-recurring`, `journal.update-recurring`, `journal.post-recurring`, month-end §3), but the web
has only the generated command forms with one signed *Amount* column and no way to see a template.

**Status.** Draft by the test author, 3 Dec 2026; open questions carry the test author's choices (the orchestrator
decides and logs them on #194). Builds on `docs/specs/slice-4/month-end.md` (§3 recurring journals, G20–G29, G50–G54),
`docs/specs/general-journal-ui.md` (the `debitCredit` grid, the running difference, the journal list and record),
`docs/specs/paged-read-models.md` (list indexes, O(page)), `docs/specs/slice-4/list-usability.md` (the query
contract), `docs/specs/ui-polish.md` (landing, record actions), `docs/specs/form-usability.md` (lines grids, blank
lines, required marks), `docs/specs/slice-3/services.md` J75–J80 (#352: Edit prefills every list from the record in
the command's line shapes), `docs/specs/ui-permissions.md` (what the person may run) and
`docs/specs/provenance-and-activity-log.md` (which commands need a reason). Amends general-journal-ui GJU1 (a
`recurringCode` filter on `journal.list`), GJU20 (the journal's *Recurring journal* field links to the template) and
its "Not in this change" (recurring journals in the web).

**Issues.** #366.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
rows, what the person sees, or a typed error (`code`, `field`). Company "Demo OÜ" with the Estonian pack (version 8 or
later), accounts as in month-end (4100 operating expenses, 2000 short-term loans, 1020 bank, 1200 receivables), fiscal
year 2026 with monthly periods open. Labels are given en / et; every new label exists in both. "Reads O(page)" is the
bound of paged-read-models: a page of *n* rows takes at most 4 × (*n* + 1) + 20 states. Ids start at RJ1.

**Server rules are not repeated here.** Codes, balance, control and VAT accounts, blocked accounts, once per date,
reversing next day, closed periods, person-only (month-end G20–G29, G52–G54). The web never decides them; it shows the
server's answer, on the field the error names.

**The examples** (sections 1 and 2): six templates, created in this order.

| Code | Description | Lines (amount: debit positive) | Reverse next day |
| --- | --- | --- | --- |
| RENT | Office rent | 4100 +500.00; 1020 −500.00 | no |
| DEPR | Depreciation of equipment | 4100 +120.00; 2000 −120.00 | no |
| INS | Insurance | 4100 +80.00; 2000 −80.00 | yes |
| LOAN-INT | Loan interest accrual | 4100 +25.50; 2000 −25.50 | yes |
| PARENT | Parent company recharge | 4100 +300.00 "Management fee" DEPT=SALES; 4100 +200.00 "IT services"; 2000 −500.00 | no |
| PARKING | Parking spaces | 4100 +60.00; 1020 −60.00 | no |

In code order they read DEPR, INS, LOAN-INT, PARENT, PARKING, RENT (ordinal: the codes are upper-case letters, digits
and hyphens). DEPT is a dimension (global 1) with the value SALES.

## 1. The list of templates (`journal.recurring-list`)

A paged query of the company's recurring journal templates (record category `ledger.recurring-journal`), entity
`recurring-journal` (a row opens `/records/recurring-journal/{code}`), label *Recurring journals* / *Korduvad kanded*,
read from a list index over the record category (paged-read-models L2: the index moves in the commit that saves the
template; simulate writes nothing). Rows:

| Column | Label en / et | Contract |
| --- | --- | --- |
| `id` | — | hidden; the code |
| `code` | Code / Kood | `[Searchable, Sortable]`: the default order, ascending |
| `description` | Description / Kirjeldus | `[Searchable]` |
| `total` | Total / Kokku | money, base currency: the sum of the template's debit lines (positive amounts) |
| `reverseNextDay` | Reverse next day / Tühista järgmisel päeval | boolean |

So the UI metadata says: `search` [code, description], `sortable` [code], `defaultSort` `code`, no filters, no
ranges. Search matches word starts of the code and the template's description (not the lines' texts), as
list-usability LU10.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RJ1 | The shipped modules | Read `GET /contracts` (UI metadata `queries`) | `journal.recurring-list` as the table above: entity `recurring-journal`, label, visible columns `code`, `description`, `total`, `reverseNextDay` with en and et labels, `total` money without a currency field, the search / sortable / default sort above, `filters` and `ranges` empty |
| RJ2 | The examples | `journal.recurring-list` | DEPR, INS, LOAN-INT, PARENT, PARKING, RENT. RENT: id RENT, description "Office rent", total 500.00, reverseNextDay false; INS reverseNextDay true; LOAN-INT total 25.50; PARENT total 500.00 (300.00 + 200.00, the debits; not 1000.00, not 300.00) |
| RJ3 | The examples | `q=rent`; `q=RENT`; `q=par`; `q=accrual`; `q=office`; `q=ent`; `q=fee` | RENT (code and "Office rent"; PARENT and "Parent" do not match: not a word start); the same; PARENT, PARKING; LOAN-INT; RENT; none; none (the lines' texts are not searched) |
| RJ4 | The examples | `sort=code`; `sort=-code` | As RJ2; the exact reverse |
| RJ5 | RENT | `journal.update-recurring` RENT with description "Office and parking rent" and lines 4100 +550.00 / 1020 −550.00; read the list with `q=parking` | RENT (now also found by its new description) and PARKING; RENT's total 550.00. The change is listed in the same commit (read your writes); RENT is listed once |
| RJ6 | 230 templates T001 … T230 created in a random order | Page with `limit` 100 through the cursors | 100, 100, 30 rows; every template exactly once, T001 … T230 in code order; the last page has no `Next`; each page reads O(page) |
| RJ7 | Our company with RENT; another company of the tenant with its own RENT ("Garage rent") and DEPR | `journal.recurring-list` in each company | Each sees only its own templates: ours RENT "Office rent"; theirs DEPR, RENT "Garage rent" |
| RJ8 | The examples | Simulate `journal.create-recurring` WATER | The list reads exactly as before: simulate writes no index entry |
| RJ9 | Random creates and changes of templates (some refused: duplicate codes, unbalanced lines) | Any `q`, `sort` and `limit`, through every cursor; on the live kernel and on its replay | Exactly the saved templates that match, in the requested order, each once; the replayed kernel reads the same pages (property) |
| RJ10 | The same commands on the in-memory and the PostgreSQL kernel | Read `journal.recurring-list` page by page, the record RENT and PARENT, the lookup `recurring-journal` and `journal.list?recurringCode=RENT` | Identical rows, cursors, records and options on both |

## 2. The template record (`recurring-journal`)

`GET /records/recurring-journal/{code}` reads one template of the caller's company: record
`ledger.recurring-journal/{company}:{code}` (its History is the record's versions), label *Recurring journal* /
*Korduv kanne*, title field `code`, no number field, no status, `journal: false` (a template posts nothing), history
true, no restore. Fields:

| Field | Label en / et | Value |
| --- | --- | --- |
| `code` | Code / Kood | the code |
| `description` | Description / Kirjeldus | the text of every journal posted from it |
| `reverseNextDay` | Reverse next day / Tühista järgmisel päeval | boolean |
| `total` | Total / Kokku | money, base currency: the sum of the debit lines |
| `lines` | Lines / Read | one per template line, in the order of the template |

Lines carry what the record shows **and**, under the command's own member names, what `journal.update-recurring`
takes (`account`, `amount`, `description`, `dimensions`), so *Edit* copies them by name (services J76, #352):

| Line field | Label en / et | Value |
| --- | --- | --- |
| `lineNo` | Line / Rida | hidden; from 1 |
| `account` | Account / Konto | the account number, a reference to `account` (a link to the account record) |
| `accountName` | Account name / Konto nimi | the account's name **today** (a template is not posted; open question 5), or null |
| `description` | Description / Kirjeldus | the line's own text, or **null** when it has none (never the template's description: Edit must send the line as it is) |
| `debit` | Debit / Deebet | money; the amount when positive, else 0 |
| `credit` | Credit / Kreedit | money; minus the amount when negative, else 0 |
| `amount` | Amount / Summa | hidden; the signed amount as the template keeps it (debit positive), the command's member |
| `dimensions` | Dimensions / Dimensioonid | hidden; the line's dimension values as the command takes them, `[{ dimension, value }]` in the order given, or null for none |
| `dimensionValues` | Dimensions / Dimensioonid | the same as one text, `CODE=VALUE` joined by `, `; null for none (as general-journal-ui GJU20) |

**Related list** *Posted journals* / *Kirjendatud kanded* (id `postings`): `journal.list` with filter
`recurringCode` = the code (section 5), columns `number`, `postingDate`, `status`, `total`, `reversedOn`; newest first
as the journal list; a row opens its general journal record.

**Actions**, in this order:

1. **Post now** / **Kirjenda kohe**: `journal.post-recurring`, prefill `code` = `$self`, `postingDate` = `$today`.
2. **Edit** / **Muuda**: `journal.update-recurring`, prefill `code` = `$self`, `description` = `description`, `lines` =
   `lines`, `reverseNextDay` = `reverseNextDay`, `expectedVersion` = `$version` (open question 3).

Neither has a condition: a template has no status (open question 11: no delete or block yet).

| # | Given | When | Then |
| --- | --- | --- | --- |
| RJ20 | RENT | `GET /records/recurring-journal/RENT` | Stream `ledger.recurring-journal/{company}:RENT`, version 1; code RENT, description "Office rent", reverseNextDay false, total 500.00; lines (1, 4100, 4100's name, description null, debit 500.00, credit 0, amount 500.00, dimensions null, dimensionValues null), (2, 1020, 1020's name, null, debit 0, credit 500.00, amount −500.00, null, null) |
| RJ21 | PARENT (DEPT=SALES on line 1) | Read PARENT | Lines: (1, 4100, "Management fee", debit 300.00, amount 300.00, dimensions [{ DEPT, SALES }], dimensionValues "DEPT=SALES"), (2, 4100, "IT services", debit 200.00, no dimensions), (3, 2000, description null, credit 500.00, amount −500.00); total 500.00. A line with two dimensions shows `DEPT=SALES, PROJECT=WEB` and both in `dimensions`, in the order given |
| RJ22 | RENT version 1 | `journal.update-recurring` RENT lines 4100 +550.00 / 1020 −550.00 (month-end G22); read RENT | Version 2: the new lines and total 550.00, description kept; the record's History has versions 1 and 2 |
| RJ23 | RENT; then 4100 renamed (`account.update`) | Read RENT | Line 1 shows 4100's new name (the template is not posted; contrast GJU24) |
| RJ24 | No template WATER; another company's DEPR while ours has none | Read WATER; read DEPR | "This record does not exist." (null, 404) for both |
| RJ25 | The shipped ledger module | The record definition | Category `ledger.recurring-journal`; title field `code`; no number or status field; `journal` false; history true; no restore; the related list `postings` (`journal.list`, filter `recurringCode`, labels *Posted journals* / *Kirjendatud kanded*, the columns above); the two actions with exactly the prefills, labels and no conditions above |
| RJ26 | RENT posted on 31 Oct (GJ-1), a manual journal "Office rent correction" on 15 Nov (GJ-2), RENT on 30 Nov (GJ-3), PARKING on 30 Nov (GJ-4), RENT-2 on 1 Dec (GJ-5); GJ-1 reversed on 31 Oct | `journal.list?recurringCode=RENT`; with `status=reversed`; `recurringCode=PARKING`; `recurringCode=DEPR`; `recurringCode=rent` alone, with `status=posted` and with `sort=number` | GJ-3, GJ-1 (not GJ-2: no template, though its text says rent; not GJ-5: RENT-2 is another template); GJ-1; GJ-4; none; GJ-3, GJ-1; GJ-3; GJ-1, GJ-3 (the code matches whatever its case) |
| RJ27 | 120 postings of RENT on 120 dates of 2026 and 120 manual journals | `journal.list?recurringCode=RENT` with `limit` 50 through the cursors | 50, 50, 20 rows: exactly RENT's journals, newest first, each once; each page reads O(page) (a partition of the journal list index per template) |
| RJ28 | The record RENT in the web, its posted journals GJ-3 (posted) and GJ-1 (reversed) | Read it | Header: *RENT*, Description, Reverse next day *No* / *Ei*, Total 500.00. The lines table shows Account (a link to the account), Account name, Description, Debit, Credit, Dimensions; no Amount column. The section *Posted journals* lists GJ-3 and GJ-1 with their status, GJ-3 a link to `/records/general-journal/GJ-3`. Buttons *Post now* and *Edit* |
| RJ29 | The person may run neither `journal.post-recurring` nor `journal.update-recurring` in this company (`/me/commands`, ui-permissions U66) | Read RENT | The record and its lines show; no *Post now*, no *Edit* (U70) |

## 3. The lookup (`recurring-journal`)

`GET /lookup/recurring-journal?q=` offers the company's templates for a code field: id and label the code, detail
the description; matching as other lookups (an option whose code starts with the text, or whose code or description
has a word starting with it, case-insensitive), in code order, at most the limit, read from the list index (O(limit)).
`journal.post-recurring` and `journal.update-recurring` mark `code` as a reference to `recurring-journal`
(`[Reference]`), so their generated forms and the palette's *Post recurring journal* offer a picker;
`journal.create-recurring` does not (its code is new).

| # | Given | When | Then |
| --- | --- | --- | --- |
| RJ30 | The examples | Lookup with `""`; `par`; `accrual`; `""` limit 2 | DEPR, INS, LOAN-INT, PARENT, PARKING, RENT (option RENT: id RENT, label RENT, detail "Office rent"); PARENT, PARKING; LOAN-INT; DEPR, INS |
| RJ31 | RJ7's two companies | Lookup `rent` in ours | RENT "Office rent" only |
| RJ32 | The shipped modules | UI metadata | Lookup `recurring-journal` listed; the `code` field of `journal.post-recurring` and of `journal.update-recurring` has reference `recurring-journal`; `journal.create-recurring`'s `code` has none |

## 4. The forms

### 4.1 Create (`journal.recurring`)

A designed form view on `journal.create-recurring`, title *New recurring journal* / *Uus korduv kanne*; a header
section (code, description wide, reverse next day) and a lines section *Journal lines* / *Kanderead* holding `lines`;
field hint `"lines[].amount": { "debitCredit": true }`. Everything general-journal-ui §3 says about `debitCredit` holds
here unchanged: *Debit* and *Credit* cells, amount = debit − credit, a row with both is invalid, server errors on
`lines[i].amount` on the filled cell, the running *Total debit*, *Total credit* and **Difference** computed exactly in
decimal, and the submit button (*Create recurring journal* / *Loo korduv kanne*, the command's label) disabled while
the difference is not 0.00 or a row has both (open question 8). No posting date, no *Reverse on*, no *Reason*
(`journal.create-recurring` is not `[RequiresReason]`).

### 4.2 Change (`journal.update-recurring`)

A designed form view on `journal.update-recurring`, title *Change recurring journal* / *Muuda korduvat kannet*, the
same sections and hint as 4.1. Opened from the record's *Edit*, it is prefilled from the record (RJ25's prefill), with
`code` locked (the record's own reference) and simulated on opening, as every record action (ui-polish U6).

### 4.3 Post now (`journal.post-recurring`)

A designed form view on `journal.post-recurring`, title *Post recurring journal* / *Kirjenda korduv kanne*,
`preview: journal-lines`, `defaults.postingDate` = `$today`, one section with `code` and `postingDate`. From the
record's *Post now* it opens prefilled with the code (locked) and today, and simulates at once: the Simulation panel
shows the journal that would post (lines with account names, debit and credit, the preview number *GJ-n (preview,
not drawn)*) before anything is posted (month-end G2). The button is *Post recurring journal* / *Kirjenda korduv
kanne*; no *Reason* (`journal.post-recurring` is not marked).

| # | Given | When | Then |
| --- | --- | --- | --- |
| RJ40 | The shipped ledger module | Read `GET /views` | Form views `journal.recurring` (on `journal.create-recurring`), `journal.update-recurring` (on `journal.update-recurring`) and `journal.post-recurring` (on `journal.post-recurring`) as above: titles, sections (header fields code, description wide, reverseNextDay; a lines section *Journal lines* / *Kanderead* with `lines`), `fieldHints["lines[].amount"].debitCredit` true on the first two; `preview` `journal-lines` and `defaults.postingDate` `$today` on the third, which has fields code and postingDate; keywords of `journal.recurring` en *recurring journal*, et *korduv kanne*; every field, hint and default names a field of its command; `validateView` accepts them with the real contracts |
| RJ41 | The create form | Read it | Fields *Code*, *Description*, *Reverse next day* (a yes/no field as elsewhere); a grid with *Account*, *Debit*, *Credit*, *Description* per line and no *Amount* cell; no *Posting date*, no *Reason* |
| RJ42 | The create form | Code RENT, description "Office rent"; line 1 account `4100` + Tab, *Debit* 500.00; line 2 account `1020` + Tab, *Credit* 500.00; *Create recurring journal* | `journal.create-recurring` executed once with code RENT, description "Office rent", reverseNextDay false (an untouched *Reverse next day* is sent as false or left out for the contract's default, never as an empty value or null, which the contract does not take), lines (4100, 500.00) and (1020, −500.00); the last simulation sent exactly the same lines |
| RJ43 | Debit 500.00, credit 499.99 | Read the summary; click *Create recurring journal*; Ctrl+Enter | *Difference* 0.01; the button is disabled; nothing executed. Credit 500.00: *Difference* 0.00, enabled. Debits 0.10 and 0.20 against credit 0.30: 0.00 and enabled (exact decimals) |
| RJ44 | Line 1 debit 500.00 and credit 200.00 | Read the row | *Enter a debit or a credit, not both.* on its Debit or Credit cell; the button disabled; no simulation sends that line's amount |
| RJ45 | A balanced form; the server refuses with `journal.recurring-exists` at `code`, `journal.control-account` at `lines[0].account` and `journal.amount-invalid` at `lines[1].amount` | Create | The first message on *Code*, the second on *Account, Line 1*, the third on *Credit, Line 2* (the filled cell) |
| RJ46 | Estonian UI | Read and fill the create form | *Uus korduv kanne*, *Kood*, *Kirjeldus*, *Tühista järgmisel päeval*, *Konto*, *Deebet*, *Kreedit*, *Vahe*; `500,00` in *Deebet, Rida 1* and *Kreedit, Rida 2* sends 500.00 and −500.00; button *Loo korduv kanne* |
| RJ47 | The web, after `journal.create-recurring` RENT committed (the result carries the saved record `ledger.recurring-journal/{company}:RENT`, shown as `record.saved`) | The result | It lands on `/records/recurring-journal/RENT`, notice *Saved* / *Salvestatud* (ui-polish U51: no number was drawn) |
| RJ48 | RENT version 3, the web on its record | Click *Edit* | *Change recurring journal* opens with *Code* RENT (locked), *Description* "Office rent", *Reverse next day* off, *Account, Line 1* 4100 with *Debit, Line 1* 500.00 and *Credit, Line 1* empty, *Account, Line 2* 1020 with *Credit, Line 2* 500.00; no line 3. The simulation on opening runs without a field being touched and sends code RENT, description "Office rent", reverseNextDay false, `expectedVersion` 3 and the lines (4100, 500.00), (1020, −500.00): only the command's line members (no `debit`, `credit`, `accountName`, `lineNo`, `dimensionValues`), no description on a line that has none |
| RJ49 | PARENT, the web on its record | *Edit* | Three lines as on the record: *Description, Line 1* "Management fee", *Debit, Line 1* 300.00; line 2 "IT services", 200.00; line 3 2000, *Credit* 500.00, no description. The simulation sends line 1 with `dimensions` [{ DEPT, SALES }] (kept though the grid does not show dimensions), lines 2 and 3 without |
| RJ50 | RJ48 | Type 550.00 over *Debit, Line 1* and *Credit, Line 2*; *Change recurring journal* | `journal.update-recurring` executed once with code RENT, description "Office rent", reverseNextDay false, expectedVersion 3, lines (4100, 550.00), (1020, −550.00); the last simulation sent the same. *Add line* adds a line 3 after the two, which keep their values. On INS (reverse next day yes), choosing *No* sends reverseNextDay false (not left out: a left-out member keeps the stored yes) |
| RJ51 | RENT and PARENT (with its dimensions and the line without a description) | `journal.update-recurring` with every member exactly as the record shows it, lines copied by name from the record's lines (the *Edit* form submitted unchanged); also with amounts written at another scale (500 for 500.00) | Accepted, simulated and executed alike; nothing saved: no new record version, no events, the list and the record read as before (J78) |
| RJ52 | RENT at version 2 | `journal.update-recurring` RENT with `expectedVersion` 1; with 2; without | `journal.recurring-version-conflict` (`expectedVersion`, rule `version-current`, args `code` RENT, `version` 2), nothing saved; version 3 saved; saved without a check (as month-end G22) |
| RJ54 | A balanced create form whose last simulation is not of what it holds now (a cell changed since, or no simulation has run yet); the fresh simulation answers `journal.control-account` at `lines[0].account` | *Create recurring journal* | Before anything is executed the form simulates exactly the payload it would send and waits for the answer; the refusal shows on *Account, Line 1* and nothing is executed. When that simulation succeeds, the form executes once, exactly the payload it simulated. The same for *Change recurring journal* and *Post recurring journal* (decision below) |
| RJ53 | PARENT version 1 | *Edit*: change line 2 to 250.00 and line 3 to −550.00 (credit 550.00); save | Version 2: line 1 unchanged with DEPT=SALES and "Management fee", line 2 250.00 "IT services", line 3 −550.00 without a description; description and reverseNextDay unchanged |

## 5. Post now and the posted journals

`journal.list` gains a filter `recurringCode` (`[Filter]` on `GeneralJournalListRow.RecurringCode`, served by a
partition of the journal list index per template so a page reads O(page)); the general journal record's and the
list's `recurringCode` become a reference to `recurring-journal` (a link to the template). The grid view
`journal.list` keeps its filters (status, posting date): the new filter serves the template's *Posted journals*.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RJ60 | RENT, the web on its record, today 2026-11-30 | Click *Post now* | *Post recurring journal* opens with *Code* RENT (locked) and *Posting date* 2026-11-30, and simulates `journal.post-recurring` { code RENT, postingDate 2026-11-30 } at once; the Simulation panel shows 4100 debit 500.00 and 1020 credit 500.00 with their account names and *GJ-1 (preview, not drawn)*; nothing is executed until *Post recurring journal* |
| RJ61 | RJ60 | *Post recurring journal* | `journal.post-recurring` executed once with code RENT and posting date 2026-11-30, the same payload as the last simulation; the result lands on `/records/general-journal/GJ-1` with *Posted GJ-1* / *Kinnitatud GJ-1* (GJU28); that record's *Recurring journal* shows RENT as a link to `/records/recurring-journal/RENT` |
| RJ62 | RENT already posted for 30 Nov as GJ-1 | *Post now*, *Post recurring journal* on 30 Nov | The server refuses `journal.recurring-already-posted` at `postingDate`: its message (naming RENT, the date and GJ-1) shows on *Posting date* (`aria-invalid`); nothing posted |
| RJ63 | November closed | *Post now* on 30 Nov | `period.closed` at `postingDate` shows on *Posting date* with its next step *Reopen period* when the person may run `period.reopen` (E26) |
| RJ64 | 4100 blocked after RENT was saved (month-end G26) | *Post now* | The server's `account.blocked` at `lines[0].account` (a field the form does not have) shows in the form's error list with its message; nothing posted |
| RJ65 | The post form | Read it; post with nothing typed but the prefill | No *Reason* field; the payload has no `provenance` and no `reason` (PV53) |
| RJ66 | GJ-1 posted from RENT | `GET /records/general-journal/GJ-1` in the web | *Recurring journal* RENT is a link; a click opens RENT in the app (once) |

## 6. Navigation, permissions and labels

| # | Given | When | Then |
| --- | --- | --- | --- |
| RJ70 | The shipped ledger module | Read `GET /views` | A grid view `journal.recurring-list` on query `journal.recurring-list`, titled *Recurring journals* / *Korduvad kanded*, columns code, description, total, reverseNextDay; no filters; `create` `{ view: journal.recurring }`; section `finance` (the Finance section's title and order) at `navOrder` 25, right after *General journals* (20) and before *Open items* (30); no `scope` (every user reads; the server refuses what they may not run); keywords en *recurring journal*, *standard journal*, et *korduv kanne*, *püsikanne*. The sidebar shows it under Finance; Ctrl+K "recurring" or "korduv" offers the list and *New recurring journal* |
| RJ71 | The person may run `journal.create-recurring` | Open *Recurring journals* | The list offers *New recurring journal*, which opens `/views/journal.recurring`. Without it in `/me/commands`: no *New* button (U69); the list still shows |
| RJ72 | Scopes as month-end G51 | — | The three commands stay `ledger.post`; reads (list, record, lookup) need no scope beyond company membership, as `journal.list`. An agent is refused the commands (`journal.person-only`, G52) whatever the web offers |
| RJ73 | Estonian UI | The list, the record, the forms | Every label above in Estonian: *Korduvad kanded*, *Korduv kanne*, *Kood*, *Kirjeldus*, *Kokku*, *Tühista järgmisel päeval*, *Read*, *Konto*, *Konto nimi*, *Deebet*, *Kreedit*, *Dimensioonid*, *Kirjendatud kanded*, *Kirjenda kohe*, *Muuda*, *Uus korduv kanne*, *Muuda korduvat kannet*, *Kirjenda korduv kanne* |

## 7. The main flow end to end (mock API)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RJ80 | The mock API (serving the ledger views, the template commands and reads, and the general journal list and record as the server does), admin@dev, today 2026-11-30 | Finance → *Recurring journals* → *New recurring journal*; RENT "Office rent", 4100 debit 500.00, 1020 credit 500.00; *Create recurring journal* | Lands on RENT's record with *Saved*; its lines show 4100 debit 500.00 and 1020 credit 500.00; the list shows RENT with total 500.00 |
| RJ81 | RJ80 | *Edit* | The form shows both lines with their amounts in Debit and Credit; change both to 550.00; *Change recurring journal*: back on RENT with 550.00 on both lines |
| RJ82 | RJ81 | *Post now*; read the Simulation; *Post recurring journal* | The Simulation shows 4100 and 1020 with 550.00 before posting; posting lands on GJ-1 with *Posted GJ-1* and Recurring journal RENT; back on RENT, *Posted journals* lists GJ-1 |
| RJ83 | RENT posted for 30 Nov (seeded through the REST commands) | *Post now* on 30 Nov; *Post recurring journal* | The form stays; *Posting date* is marked invalid with the refusal naming GJ-1 (RJ62) |

## Invariants touched (property-tested)

- Paging `journal.recurring-list` with any search, sort and limit returns every matching template exactly once, in
  order (RJ6, RJ9); the list and `journal.list?recurringCode=` read O(page) (RJ6, RJ27).
- Replay = state: the replayed kernel reads the same pages (RJ9); both kernels read the same (RJ10).
- Simulate writes nothing: no list entry from a simulated template (RJ8); every form simulates and commits the same
  payload (RJ42, RJ50, RJ61).
- Edit round trip: for any template, the record's lines copied by name are exactly the template's lines, so the
  unchanged *Edit* saves nothing (RJ51, property), and debit − credit = amount, total = sum of debits on every line.
- Company scoping of the list, record and lookup (RJ7, RJ24, RJ31).
- Balance stays the server's rule: the forms' difference is display only and never replaces `journal.unbalanced`.

## Not in this change

- **Schedules from the template.** A template has no schedule of its own; a schedule runs it (`schedule.create` with
  the step `journal.post-recurring` `{"code":"RENT"}`, month-end G27, Setup → Schedules). A *Schedule* action on the
  record would need a prefill of a step with a literal object (open question 2).
- Deleting or blocking a template (no command exists; open question 11), copying a template, *Post now* for several
  templates at once (BC's recurring journal batch), variable or balance-type amounts (month-end "Not in this stream").
- The date a template was last posted as a list column (needs a per-template read of its journals; the record's
  *Posted journals* shows it).
- Showing dimensions in the forms' grid: the generated lines grid does not show a line's nested dimensions (as the
  general journal form); Edit keeps them (RJ49, RJ53) but a new line gets none from the web.
- Restoring an earlier template version from History (needs a restore command; *Edit* from the current version
  covers the need).

## Decided in implementation

- **Debit/Credit forms open with two blank lines** (orchestrator, #366): a form whose view has `debitCredit` on a lines
  field and that is opened with no lines given (a new template; also *New general journal*, `journal.general`) shows two
  blank lines, so the first two accounts and amounts can be typed at once (RJ80 fills *Account, Line 2* on a fresh form).
  Blank lines are never sent, to simulate or to commit (form-usability decision 9); prefilled lines (Edit, RJ48) are
  shown as they are, without extra blank lines.
- **Post runs on a fresh simulation of the exact payload** (orchestrator, review of #366). When the last simulation is
  not of the payload the button would send (a field changed since, the debounce has not fired, or none ran), the button
  first simulates exactly that payload and waits for it. A refused simulation shows its errors on their fields and
  nothing is executed; an accepted one is followed by the execution of the same payload. So "simulate and commit run the
  same payload" (RJ42, RJ50, RJ61) holds by construction, and a stale preview never stands in for the posted one (RJ54).
- **The template filter of `journal.list` ignores case** (review of #366), as every list filter does (`ListKeys.Id`):
  `recurringCode=rent` lists RENT's journals alone, with a status and with any sort (RJ26).

## Open questions (with the test author's choices)

1. **Names.** Query and grid view `journal.recurring-list`, record entity and lookup `recurring-journal` (route
   `/records/recurring-journal/RENT`), form views `journal.recurring` (create), `journal.update-recurring` (change;
   the view id equals the command's name, as `project.update`) and `journal.post-recurring`. *Recurring journals* /
   *Korduvad kanded* at Finance `navOrder` 25.
2. **No schedule on the template.** The brief mentions a schedule in the update form; the template record has none
   (month-end: a schedule is its own record whose step names the template). Chosen: the update form changes only what
   `journal.update-recurring` takes. Follow-up: a *Schedule monthly* action prefilling `schedule.create` once record
   actions can prefill a step.
3. **Expected version on `journal.update-recurring`** (a small contract addition: `long? ExpectedVersion = null`,
   error `journal.recurring-version-conflict`, as `account.update` and `customer.update`). *Edit* replaces the whole
   list of lines, so without it two people editing the same template lose one change silently. Chosen: add it (RJ52)
   and prefill `$version`. Alternative: leave the command as it is and accept last-writer-wins.
4. **Posted journals through `journal.list`** with a new `recurringCode` filter and an index partition per template
   (amends GJU1: the query's `filters` become [status, recurringCode]; the grid view does not show the new filter)
   rather than a list embedded in the record, which would grow with every month and could not page.
5. **Account names on the template are today's** (the chart of accounts as it is), unlike a posted journal's
   (ADR 0013), because nothing has been posted from the template's lines as such; each posted journal keeps its own.
6. **Dimensions on the record line** are carried twice: hidden `dimensions` in the command's shape (so *Edit* copies
   them, #352) and the text `dimensionValues` for display (record line tables have no nested lists, GJU open
   question 8). If the metadata generator cannot carry a hidden nested list on a record line, the implementer says so
   and the orchestrator decides (do not drop dimensions on Edit).
7. **Reasons.** None of the three commands is `[RequiresReason]` (provenance-and-activity-log section 3), so the
   forms ask for none. Chosen: keep it so: the template is the agreed entry and a schedule posts it unattended.
   Alternative: mark `journal.update-recurring` as a settings change (it changes what a person's schedule posts).
8. **Submit disabled while unbalanced** on the template forms too: the `debitCredit` grid behaves the same wherever it
   is used (general-journal-ui open question 4); the server still refuses `journal.unbalanced`.
9. **An unchanged Edit saves nothing** (RJ51) and the result stays on the form page (*Done*, U52) because no record
   was saved; alternative: land back on the record with a notice *No changes*.
10. **A lookup and `[Reference]` on `code`** of `journal.post-recurring` and `journal.update-recurring`, so the palette's
    generated forms offer a picker instead of a free text code. Chosen: add them (RJ30–RJ32).
11. **No delete or block** of a template in this change: no command exists. Recommend a follow-up
    `journal.delete-recurring` (a record can be removed; posted journals keep their `recurringCode`) or a `blocked`
    flag that `journal.post-recurring` refuses.
12. **Line description null** on the record when the line has none (the posted journal shows the template's
    description there, GJU20), so the unchanged *Edit* sends the line as it is and saves nothing (RJ51).
