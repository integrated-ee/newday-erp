# General journal in the web — list, record, entry form with debit and credit, reverse; an account's entries

**Goal.** An accountant posts a manual general journal from the web the way Business Central's General Journal works:
a lines grid with an account picked by number or name, separate *Debit* and *Credit* columns, a running difference
that must be 0.00 before *Post*, and the simulated entry shown before anything is posted. Posted journals have a list
(search, posting date range, paging, newest first) and a record with their lines, explain and *Reverse*. An account's
record shows its G/L entries, each linking to the document or journal that posted it. Today (Villem, 2 Dec 2026) the
commands exist (`journal.post`, `journal.reverse`, docs/specs/slice-4/month-end.md) but the web has no way to post a
manual journal except the generated command form with one signed *Amount* column.

**Status.** Draft by the test author, 2 Dec 2026; open questions carry the test author's choices (the orchestrator
decides and logs them on #194). Builds on `docs/specs/slice-4/month-end.md` (§1 general journal, §2 reversing),
`docs/specs/paged-read-models.md` (list indexes, O(page)), `docs/specs/slice-4/list-usability.md` (the query contract:
`[Searchable]`, `[Sortable]`, `[Filter]`, `[RangeFilter]`; the list screen), `docs/specs/ui-polish.md` (landing on the
record, navigation, record links) and `docs/specs/form-usability.md` (lines grids, pickers, required marks, blank
lines). Amends month-end "Not in this stream" (*the designed general journal screen*) and chart-of-accounts A8 (an
account's journal lines gain their source document).

**Issues.** #363.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
rows, what the person sees, or a typed error (`code`, `field`). Company "Demo OÜ" with the Estonian pack (version 8 or
later: series `GJ`), accounts as in month-end (4100 operating expenses, 2000 short-term loans, 1020 bank, 1200
receivables). Labels are given en / et; every new label exists in both. "Reads O(page)" is the bound of
paged-read-models: a page of *n* rows takes at most 4 × (*n* + 1) + 20 states. Ids start at GJU1.

**Server rules are not repeated here.** Balanced entries, control and VAT accounts refused, direct posting, blocked
accounts, closed and soft-closed periods, the automatic reversal, `journal.reverse` and its refusals, person-only
journals: month-end G1–G19 and G52. The web never decides them; it shows the server's answer.

**The examples** (section 1): GJ-1 … GJ-12 posted in number order, each 4100 +100.00 × *n* / 2000 −100.00 × *n*:

| No. | Posting date | Description | No. | Posting date | Description |
| --- | --- | --- | --- | --- | --- |
| GJ-1 | 2026-10-25 | October rent accrual | GJ-7 | 2026-11-15 | Insurance prepayment |
| GJ-2 | 2026-10-31 | Office supplies correction | GJ-8 | 2026-11-20 | Depreciation November |
| GJ-3 | 2026-11-01 | Rent reclassification | GJ-9 | 2026-11-30 | Bonus accrual |
| GJ-4 | 2026-11-05 | Bank fee correction | GJ-10 | 2026-11-30 | November rent accrual |
| GJ-5 | 2026-11-05 | Loan interest accrual | GJ-11 | 2026-12-01 | December opening correction |
| GJ-6 | 2026-11-10 | Parent company recharge | GJ-12 | 2026-11-02 | Fuel cards |

Newest first they read GJ-11, GJ-10, GJ-9, GJ-8, GJ-7, GJ-6, GJ-5, GJ-4, GJ-12, GJ-3, GJ-2, GJ-1 (GJ-10 before GJ-9:
number order, not text order; GJ-12 by its date).

## 1. The list of general journals (`journal.list`)

A paged query of the company's posted general journals (`ledger.journal` streams), entity `general-journal` (a row
opens `/records/general-journal/{number}`), label *General journals* / *Pearaamatu kanded*, read from a list index
(paged-read-models) like the document lists. Rows:

| Column | Label en / et | Contract |
| --- | --- | --- |
| `id` | — | hidden; the journal number |
| `number` | Number / Number | `[Searchable, Sortable]` |
| `postingDate` | Posting date / Kande kuupäev | `[Sortable(Descending), RangeFilter]`: the default order |
| `description` | Description / Kirjeldus | `[Searchable]` |
| `total` | Total / Kokku | money, base currency: the sum of the debit lines as posted; explain = the document (`ExplainDocument("number")`) |
| `status` | Status / Olek | `[Filter]`, options `posted` Posted / Kinnitatud, `reversed` Reversed / Storneeritud (`journal.reverse` committed) |
| `reverseOn` | Reverses itself on / Tühistub kuupäeval | the automatic reversal date (`reverseOn` of `journal.post`), or null |
| `reversedOn` | Reversed on / Storneeritud kuupäeval | the date of `journal.reverse`, or null |
| `recurringCode` | Recurring journal / Korduv kanne | the template it was posted from, or null |

So the UI metadata says: `search` [number, description], `sortable` [number, postingDate], `defaultSort`
`-postingDate`, `filters` [status], `ranges` [postingDate]. Default order: posting date descending, then number
descending in number order. Search, sort, ranges, cursors and refusals behave exactly as list-usability §1–§2.

| # | Given | When | Then |
| --- | --- | --- | --- |
| GJU1 | The shipped modules | Read `GET /contracts` (UI metadata `queries`) | `journal.list` as the table above: entity `general-journal`, label, visible columns `number`, `postingDate`, `description`, `total`, `status`, `reverseOn`, `reversedOn`, `recurringCode` with en and et labels, `total` money with explain `document` / `number`, the two status options, and the search / sortable / default sort / filters / ranges above |
| GJU2 | The examples | `journal.list` | The twelve journals newest first (above). GJ-1: number GJ-1, posting date 2026-10-25, description "October rent accrual", total 100.00, status `posted`, reverseOn, reversedOn and recurringCode null; GJ-12's total 1200.00 |
| GJU3 | The examples | `q=rent`; `q=RENT`; `q=accrual`; `q=gj-1`; `q=ent`; `q=parent` | GJ-10, GJ-3, GJ-1 (word starts; "Parent" does not match `rent`); the same; GJ-10, GJ-9, GJ-5, GJ-1; GJ-11, GJ-10, GJ-12, GJ-1 (numbers starting GJ-1, newest first); none; GJ-6 |
| GJU4 | The examples | `postingDateFrom=2026-11-01&postingDateTo=2026-11-30`; only `From` 2026-11-30; only `To` 2026-10-31; `From` after `To` | GJ-10, GJ-9, GJ-8, GJ-7, GJ-6, GJ-5, GJ-4, GJ-12, GJ-3 (both ends included); GJ-11, GJ-10, GJ-9; GJ-2, GJ-1; none (not an error) |
| GJU5 | The examples; GJ-2 reversed on 30 Nov (`journal.reverse`) | `status=reversed`; `status=posted`; no status | GJ-2 with status `reversed`, reversedOn 2026-11-30, its total still 200.00; the other eleven newest first; all twelve. The reversal is listed in the same commit (read your writes) |
| GJU6 | The examples | `sort=number`; `sort=-number`; `sort=postingDate` | GJ-1, GJ-2, …, GJ-9, GJ-10, GJ-11, GJ-12 (number order); the exact reverse; the exact reverse of GJU2 |
| GJU7 | GJ-1 with `reverseOn` 2026-12-01 (month-end G11) | `journal.list` | GJ-1 with reverseOn 2026-12-01 and status `posted`: the automatic reversal is not a `journal.reverse` |
| GJU8 | Template RENT (month-end G20); `journal.post-recurring` RENT 1 Dec | `journal.list` | The posted journal with description "Office rent" and recurringCode `RENT` |
| GJU9 | 230 journals | Page with `limit` 100 through the cursors | 100, 100, 30 rows; every journal exactly once, newest first; the last page has no `Next`; each page reads O(page) |
| GJU10 | Our company with GJ-1; another company of the tenant with its own GJ-1 and GJ-2 | `journal.list` in each company | Each sees only its own journals |
| GJU11 | The examples | Simulate `journal.post` (month-end G2) | The list reads exactly as before: simulate writes no index entry |
| GJU12 | Random journals (some reversing themselves), reversals and recurring postings | Any `q`, `status`, posting date range, `sort` and `limit`, through every cursor; on the live kernel and on its replay | Exactly the journals that satisfy every condition, in the requested order, each once; the replayed kernel reads the same pages (property) |
| GJU13 | The same commands on the in-memory and the PostgreSQL kernel | Read `journal.list` page by page, the record GJ-1 and `account.journal-line-list` of 4100 | Identical rows and cursors on both |

## 2. The journal record (`general-journal`)

`GET /records/general-journal/{number}` reads one journal of the caller's company: stream `ledger.journal/{company}:{no}`
(its History is the stream), label *General journal* / *Pearaamatu kanne*, title and number field `number`, status tag
`status`, `journal: true` (the entries section: every entry with document GJ-n, so the posting, its automatic reversal
and a `journal.reverse` reversal are listed together; the reversal has no number of its own, month-end G14). Fields:
`number`, `status`, `postingDate`, `description`, `reverseOn`, `reversedOn`, `recurringCode` (labels as in §1), `total`
(money, explain the document), and `lines` (*Lines* / *Read*), one per journal line in the order given:

| Line field | Label en / et | Value |
| --- | --- | --- |
| `lineNo` | Line / Rida | hidden; from 1 |
| `account` | Account / Konto | the account number, a reference to `account` (a link to the account record) |
| `accountName` | Account name / Konto nimi | the account's name as it stood when the journal was posted (ADR 0013, as explain shows it) |
| `description` | Description / Kirjeldus | the line's text, or the journal's description when the line had none (as the entry line, G1) |
| `debit` | Debit / Deebet | money; the amount when positive, else 0 |
| `credit` | Credit / Kreedit | money; minus the amount when negative, else 0 |
| `dimensions` | Dimensions / Dimensioonid | the line's dimension values as `CODE=VALUE` joined by `, `, in the order given; null for none |

Action **Reverse** / **Storneeri**: `journal.reverse` prefilled `journalNo` = `$self`, `postingDate` = `$today`, offered
while `status` = `posted`. No restore (corrections by reversal, design rule 4).

| # | Given | When | Then |
| --- | --- | --- | --- |
| GJU20 | DEPT (global 1) with SALES; month-end G1 with DEPT=SALES on the 4100 line (GJ-1) | `GET /records/general-journal/GJ-1` | Stream `ledger.journal/{company}:GJ-1`; number GJ-1, status `posted`, posting date 2026-11-30, description "November rent accrual", total 500.00, reverseOn, reversedOn, recurringCode null; lines: (1, 4100, 4100's name, "Office rent", debit 500.00, credit 0, `DEPT=SALES`), (2, 2000, 2000's name, "November rent accrual", debit 0, credit 500.00, no dimensions) |
| GJU21 | GJ-1 | `journal.reverse` GJ-1 on 30 Nov; read the record | status `reversed`, reversedOn 2026-11-30; the lines, total and posting date unchanged; the record's version moves on (its History has both events) |
| GJU22 | The shipped ledger module | The record definition | Title and number field `number`, status field `status`, `journal` and `history` true, no restore; one action `journal.reverse` with prefill `journalNo` `$self`, `postingDate` `$today`, labels *Reverse* / *Storneeri*, offered when `status` equals `posted` |
| GJU23 | No journal GJ-9; another company's GJ-1 while ours has none | Read GJ-9; read GJ-1 | "This record does not exist." (null, 404) for both |
| GJU24 | GJ-1 posted; then 4100 renamed (`account.update`) | Read GJ-1 | The 4100 line shows the name 4100 had when GJ-1 was posted |
| GJU25 | Month-end G11 (GJ-1 reversing itself on 1 Dec); G23 (posted from RENT) | Read the records | GJ-1 reverseOn 2026-12-01, status `posted`; the recurring one recurringCode `RENT` |
| GJU26 | A journal record shown in the web | Read it | The lines table shows Account (a link to the account), Account name, Description, Debit, Credit, Dimensions; the header the status tag *Posted* / *Kinnitatud* or *Reversed* / *Storneeritud*; the total explains the document (its entries) |
| GJU27 | GJ-1 posted, the web on its record, today 2026-11-30 | Click *Reverse* | The `journal.reverse` form opens prefilled with journal no. GJ-1 and posting date 2026-11-30; the server decides the rest (month-end G15–G17). A reversed journal offers no *Reverse* |
| GJU28 | The web, after `journal.post` committed GJ-1; after `journal.reverse` GJ-1 | The result | It lands on `/records/general-journal/GJ-1` (ui-polish U50), notice *Posted GJ-1* / *Kinnitatud GJ-1* after the posting |

## 3. The entry form (`journal.general`)

A designed form view on `journal.post`, title *New general journal* / *Uus pearaamatu kanne*, with the simulate preview
(`preview: journal-lines`), `defaults.postingDate` = `$today`, a header section (posting date, reverse on, description
wide) and a lines section *Journal lines* / *Kanderead* holding `lines`. The view says, as data, that a line's signed
amount is entered in two columns: field hint `"lines[].amount": { "debitCredit": true }`.

**`debitCredit`** (a new `ViewFieldHint` member) on a decimal or money field of a lines grid shows the field as two
number cells, **Debit** / **Deebet** and **Credit** / **Kreedit**, in place of the field's own cell, and sends
`amount` = debit − credit (a value in *Debit* as is, a value in *Credit* negated; BC accepts a negative number in either
column). A row with a value in both cells is invalid on that row: *Enter a debit or a credit, not both.* / *Sisesta kas
deebet või kreedit, mitte mõlemad.*, and the form neither simulates nor posts while it is. A row with neither is blank
or required as the field was (form-usability F30, decision 9). A server error on `lines[i].amount` shows on that row's
filled cell (*Debit* when both are empty).

**The running difference.** Under the grid three amounts: *Total debit* / *Deebet kokku*, *Total credit* / *Kreedit
kokku* and **Difference** / **Vahe** = total debit − total credit, computed exactly in decimal (never binary floating
point), padded to two decimals, in the UI language's number format. It is display only, like the journal totals of the
preview; the server still checks the balance (month-end G5). Each of the three is a status element (`<output>`, role
`status`) named by its label (*Difference* / *Vahe*, …). While it is not 0.00, or a row has both a debit and a credit, the **Post general
journal** / **Kirjenda pearaamatu kanne** button is disabled and Ctrl+Enter posts nothing.

| # | Given | When | Then |
| --- | --- | --- | --- |
| GJU30 | The shipped ledger module | Read `GET /views` | A form view `journal.general` on `journal.post` as above: title, `preview` `journal-lines`, `defaults.postingDate` `$today`, header fields postingDate, reverseOn, description (wide), a lines section with `lines`, `fieldHints["lines[].amount"].debitCredit` true; keywords en *general journal*, et *žurnaal*; `validateView` accepts it with the real contracts |
| GJU31 | — | `validateView` with `debitCredit` on a text field (`lines[].description`), on a top-level field that is not in a lines grid, or not `true` | `view.invalid-shape` at `fieldHints.<path>.debitCredit` |
| GJU32 | The form, 30 Nov | Read the lines grid | Columns *Account*, *Debit*, *Credit*, *Description*, (dimensions as the generated grid shows them); no *Amount* cell (`Amount, Line 1` does not exist); cells are named *Debit, Line 1*, *Credit, Line 1* |
| GJU33 | The form | Description "November rent accrual"; line 1 account picked by typing `rent` (the `posting-account` lookup asked with `rent`, option 4100 "Office rent" picked), *Debit* 500.00, description "Office rent"; line 2 account `2000` + Tab, *Credit* 500.00; *Post general journal* | `journal.post` is executed once with lines (4100, 500.00, "Office rent") and (2000, −500.00); the last simulation sent exactly the same lines (simulate and commit run the same payload) |
| GJU34 | Line 1 debit 500.00, line 2 credit 499.99 | Read the summary; click *Post general journal*; Ctrl+Enter | *Difference* shows 0.01; *Post* is disabled; nothing is executed. Change the credit to 500.00: *Difference* 0.00 and *Post* is enabled |
| GJU35 | Debits 0.10 and 0.20, credit 0.30 | Read the summary | *Difference* 0.00 and *Post* enabled (exact decimals: binary floating point would leave 0.00000000000000006 and keep it disabled) |
| GJU36 | Line 1 debit 500.00 and credit 200.00 | Read the row; Post | The row says *Enter a debit or a credit, not both.* on its Debit or Credit cell (`aria-invalid`); *Post* disabled; no simulation or execution sends 300.00, 500.00 or −200.00 for that line while it is so |
| GJU37 | — | *Debit* −100.00 on a line; *Credit* −100.00 on another. A form prefilled with lines of amount 500.00 and −500.00 | Sent as −100.00 and +100.00 (amount = debit − credit). The prefilled lines show 500.00 in *Debit, Line 1* and in *Credit, Line 2*, the other cells empty |
| GJU38 | Estonian UI | Type `500,00` in *Deebet, Rida 1* and `500,00` in *Kreedit, Rida 2* | Sent 500.00 and −500.00; *Vahe* shows 0,00; columns *Konto*, *Deebet*, *Kreedit*; button *Kirjenda pearaamatu kanne* |
| GJU39 | A balanced form; the server refuses with `journal.amount-invalid` at `lines[0].amount` and `journal.control-account` at `lines[1].account` | Post | The first message on *Debit, Line 1* (the filled cell), the second on *Account, Line 2* |
| GJU40 | The simulation answers with journal lines (4100 "Muud tegevuskulud" debit 500.00; 2000 credit 500.00) and number GJ-1 as a preview | Read the *Simulation* panel | It shows both lines with account names and amounts and *GJ-1 (preview, not drawn)*; nothing is posted (month-end G2) |
| GJU41 | Two lines balanced and a third blank line | Read the summary; Post | The blank line changes neither the totals nor the payload (form-usability decision 9) |

## 4. An account's G/L entries

The account record's related list *Journal lines* / *Kanderead* (`account.journal-line-list`, chart-of-accounts A8:
newest posting first, paged) gains the source of each line: hidden columns `sourceEntity` and `sourceId`, the record
(entity and id) of the document that posted the line's entry, and the `documentNo` column the hint
`link: { "entityField": "sourceEntity", "idField": "sourceId" }` (a column that links to another record whose entity
comes from the row). The source is the first event of the posting command whose stream belongs to a record type, as
landing does (ui-polish open question 8): a sales invoice's lines link to `sales-invoice/SI-1`, a credit memo's to
`sales-credit-memo/SC-1`, a general journal's (its posting, automatic reversal and `journal.reverse` reversal) to
`general-journal/GJ-1`. An entry whose command names no record type (a revaluation, RV-1) has null source and its
document number is plain text.

| # | Given | When | Then |
| --- | --- | --- | --- |
| GJU50 | SI-1 and SC-1 (EUR, customer C), GJ-1 (4100 / 2000) and its reversal | `account.journal-line-list` of 1200; of 4100 | 1200: SC-1's line source (`sales-credit-memo`, SC-1), SI-1's (`sales-invoice`, SI-1); 4100: both lines (`general-journal`, GJ-1). Newest first as A8 |
| GJU51 | RV-1 posted (month-end G30) | `account.journal-line-list` of 1200 | RV-1's two lines have null `sourceEntity` and `sourceId`; SI-1's still link |
| GJU52 | The shipped modules | Read the UI metadata of `account.journal-line-list` | `sourceEntity` and `sourceId` hidden; `documentNo` has `hints.link` = `{ entityField: "sourceEntity", idField: "sourceId" }` |
| GJU53 | The account 1200 record in the web, lines of SI-1, GJ-1 and RV-1 | Read *Journal lines*; click *SI-1* | *SI-1* is a link `/records/sales-invoice/SI-1`, *GJ-1* `/records/general-journal/GJ-1`; *RV-1* is plain text; a click opens SI-1 in the app (once) |

## 5. Navigation and labels

| # | Given | When | Then |
| --- | --- | --- | --- |
| GJU60 | The shipped ledger module | Read `GET /views` | A grid view `journal.list` on query `journal.list`, titled *General journals* / *Pearaamatu kanded*, columns number, postingDate, description, total, status, reverseOn, reversedOn; filters `status`, `postingDate`; `create` `{ view: journal.general }`; section `finance` at `navOrder` 20 (amended by reports-and-navigation-ui RN60, #365) and no `scope` (main navigation, every user; the server refuses agents, month-end G52); keywords en *general journal*, et *žurnaal* and *pearaamat*. The sidebar shows it; Ctrl+K "journal" or "žurnaal" offers the list and *New general journal* |
| GJU61 | Estonian UI | The list, the record, the form | Every label above in Estonian: *Pearaamatu kanded*, *Pearaamatu kanne*, *Storneeri*, *Deebet*, *Kreedit*, *Vahe*, *Deebet kokku*, *Kreedit kokku*, *Kanderead*, *Tühistub kuupäeval*, *Storneeritud kuupäeval*, *Korduv kanne*, *Konto nimi*, *Storneeritud* |

## Invariants touched (property-tested)

- Paging `journal.list` with any search, status, range, sort and limit returns every matching journal exactly once, in
  its order (GJU9, GJU12); reads stay O(page) for the list alone (GJU9).
- Replay = state: the replayed kernel reads the same pages (GJU12); both kernels read the same (GJU13).
- Simulate writes nothing: no list entry from a simulated journal (GJU11); the form simulates and posts the same
  payload (GJU33).
- Company scoping of the new list and record (GJU10, GJU23).
- Balanced entries stay the server's rule: the form's difference is display only and never replaces the server's
  `journal.unbalanced` (GJU34, month-end G5).

## Not in this change

- **Recurring journals in the web** (list, record, designed template form, *Post now*). They fit the same patterns but
  editing a template prefills a lines grid with debit and credit from the record (the class of #352); a follow-up issue
  (open question 6). The generated command forms keep working, and a posted recurring journal shows its code (GJU8).
- Foreign-currency journals (month-end: base currency only), a balancing account per line (BC's *Bal. Account No.*),
  journal batches and templates as in BC, saving an unposted journal as a draft, copying or *Post again*.
- Search and filters on an account's entries, a date filter on them, and a separate G/L entries list across accounts.
- A link from a revaluation's lines (RV-1 has no record yet) and from payment entries whose command names no record.
- Showing the account name in the form's grid before the simulation (the picker shows number and name; the preview
  shows the name, ADR 0013).

## Open questions (with the test author's choices)

1. **Names.** Query and grid view `journal.list`, record entity `general-journal` (route `/records/general-journal/GJ-1`),
   form view `journal.general`. *General journals* / *Pearaamatu kanded* in the navigation; *žurnaal* as a keyword
   because people say it (Villem's "manuaalse žurnaali konteerimine"). Alternative entity `journal` (shorter, but the
   record metadata already uses `journal` for "the document's entries").
2. **"Reversed by / of".** A `journal.reverse` reversal has no number of its own (month-end G14), so the list shows
   `status` and `reversedOn`, the automatic reversal `reverseOn`; the record lists every entry of GJ-n (posting and
   reversals) in its entries section. No separate reversal record.
3. **Debit and credit as view data.** A field hint `debitCredit: true` on `lines[].amount` rather than two members on
   the command (month-end decision 2 keeps signed amounts; design rule 5 keeps one contract). Negative numbers in
   either column are accepted and sent as debit − credit.
4. **Post disabled while unbalanced.** The orchestrator's brief asks for it; it is a client-side guard on top of the
   server's `journal.unbalanced`, not a replacement (amends form-usability decision 6 for this form only: elsewhere
   *Post* is never disabled by a client rule). The difference is computed exactly in decimal.
5. **The source of an account's line.** Hidden `sourceEntity` / `sourceId` per row and a generic column hint `link`
   (`[LinkTo("sourceEntity", "sourceId")]` or similar on the row type, the implementer names the attribute) rather
   than deriving a link from the document number's prefix, which is a number-series convention the core must not
   rely on. Found the way landing finds a record: the first event of the posting command on a record type's stream.
6. **Recurring journals** are not in this change (above). Recommend a follow-up issue "Recurring journals in the web"
   on the same `debitCredit` grid.
7. **Account names on the record** are the names at posting (ADR 0013), as the entries section (explain) shows them,
   so the two never disagree on one page. Alternative: today's name, as BC's flow field shows it.
8. **Dimensions on the record line** are one text (`DEPT=SALES, PROJECT=WEB`): the record line table has no nested
   lists. The entries section shows the global dimension slots as explain does.
