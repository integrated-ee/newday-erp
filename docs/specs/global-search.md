# Global search (#122)

**Goal.** A person presses Ctrl+K, types `si-1023`, `pohja`, `10000001` or `mari@example.com`, and the palette shows the
matching records of the company, grouped by type (customers, invoices, items, …), the best matches first; Enter opens
the record. An agent asks the same question through one MCP tool, `search`. Search never returns a record the reader
cannot read, and never lets a reader learn that such a record exists. It is built on the kernel's list index (the
machinery of paged-read-models and #327), so it is deterministic, rebuilt from committed state, the same on the
in-memory and the PostgreSQL kernel, accent-insensitive and country-neutral. Attachments' content is a later increment
(section 9).

**Status.** Draft by the orchestrator's spec agent, 14 Dec 2026, for Villem's approval (`villem-approved`). Decisions
by the orchestrator under the delegation of 5 Nov, to be logged on #194 with this spec's PR. One decision departs from
the design doc's wording ("PostgreSQL full-text search", decision 2); it is open question 1, and the design doc row
changes only with Villem's label.

**Issues.** #122 (depends on #54, #47).

**Design doc.** Main tab, *UI and UX*: "Palette (Ctrl+K). Structured search over records, views, commands and settings
that needs no AI." Platform features: "Global search — Full-text search across records and attachments (PostgreSQL
full-text search), respecting permissions, from the palette" (Proposed). Design rule 7 (untrusted input stays out of
decisions), rule 8 (country-neutral core); personal data (`docs/specs/slice-4/personal-data.md` decision 3); agent
redaction (`docs/specs/agent-redaction.md` decisions 1 and 7).

Notation as in `docs/specs/slice-1.md`: **Given** state or commands · **When** a read, a command or an action in the web
app · **Then** the answer, rows, what the person sees, or a typed error (`code`, field). A search is a read: it writes
nothing, so it has no simulation of its own; the commands that change what it finds are simulated as always (GS51).
Labels are given en / et.

**Test data.** Company **A** (country EE, the Estonian pack, every shipped module) and company **B** of the same tenant.
In A: customers **C1** *Põhja Puit OÜ* (number C-0001, registration 10000001, VAT EE100000001, e-mail
info@pohjapuit.ee; a legal person), **C2** *Pohja Kala AS* (C-0002), **C3** *Mari Maasikas* (C-0003, `naturalPerson`
true, registration 48001010007, e-mail mari@example.com), **C4** *Acme OÜ* (C-0004); vendor **V1** *Tarnija AS*
(V-0001); items **DOOR** *Door, oak* and **PUIT-1** *Puitlaud*; accounts 1000 *Cash*, 3000 *Revenue*; project WEB-1
*Acme web shop*; posted sales invoices SI-1 and SI-10 to C1, SI-100 to C4, SI-1023 to C2; purchase invoice PI-7 from V1
with vendor invoice no. *A-1001*. In B: a customer *Põhja Puit OÜ* of its own. Roles: **admin** (every command, every
company), **accountant** (the bookkeeping set, company A only), the dev **agent** acting for the accountant. Kernel
scenarios use a toy module with a record type **`toy-secret`** (category `toy.secret`, a search source titled by its
code with its name as a `Name` term, the query `toy.secret-list` and the lookup `toy-secret`), whose read needs the
operation `toy.read-secret` (decision 7); the admin has it, the accountant does not; record SECRET-1 *Puit secret*.

## Model

- **A search source** is declared per record type by the module that owns it:
  `IModuleBuilder.Search(SearchDefinition.For<TState>(entity, category, version, card))` (Kernel.Abstractions). The
  entity must be a record type registered with `RecordRead` on the same category, so every hit opens a record and is
  gated as that record is (decision 6). `card` is a pure function `(StreamId, TState) → SearchCard?` (null: the state is
  not searchable, e.g. a draft without a number):
  - `SearchCard(string Title, string? Detail, IReadOnlyList<SearchTerm> Terms)`: what a hit shows, and what is searched.
    The title and detail are shown only; only the terms are searched.
  - `SearchTerm(string Text, SearchTermKind Kind, bool Personal = false)`. `Kind` is `Code` (an identifier the reader may
    type whole: a number, a code, a registration or VAT number, an e-mail address, a vendor's invoice number) or `Name`
    (words: a name, a description). `Personal` marks a term built from a `[PersonalData]` member.
  - `SearchDefinition.NumberTitle` (bool): the title is a document number, so hits of one tier are in number order
    (`ListKeys.Number`: SI-9 before SI-10) rather than in the company's collation.
  - `SearchDefinition.Exact` (optional): `Func<ReadScope, string, CancellationToken, Task<IReadOnlyList<StreamId>>>`, the
    module's own exact match for a code the index may not hold whole (decision 4): customers and vendors read their
    party number index.
- **The index** is a kernel-owned list index per searchable type, named `search.{entity}`, over the type's category,
  written in the commit transaction of every change of a state like any list index (paged-read-models L2–L11). Its
  entries, from the card, in three partitions of the company:
  - `{company}|codes`: the folded whole text (`ListKeys.SearchFold`, cut at `ListKeys.MaxText`) of each `Code` term that
    is not personal;
  - `{company}|starts`: the folded whole text of each term that is not personal, and the first three folded characters
    of each personal term (`PersonalDataSortKey.PrefixLength`);
  - `{company}|words`: the folded text from each word start after the first (words split at spaces and punctuation, as
    `ListKeys.SearchKeys`) of each term; for a personal term only the first three characters of each.
  The index's definition version is the pair (the kernel's search layout version, the source's `version`); a change
  of either rebuilds it from the stored states on the next start (ADR 0015 item 4). Keys are folded, not collated, so
  no collation fingerprint applies. Module list indexes may not be named `search.*`.
- **Matching** (the list search of LU10 and #327, unchanged): the search text `q` and every term are folded
  (`ListKeys.SearchFold`: marks off, upper-cased invariant). A term matches when it, or the text from one of its word
  starts, starts with the folded `q`. Each match has a **tier**: `exact` — a `Code` term equals `q` (or `Exact` found
  the record); `prefix` — a term starts with `q`; `word` — only the text from a word start inside a term does.
- **Reading one type** (`GlobalSearch.SearchAsync`, Kernel.Abstractions, the same code on both kernels): the `Exact`
  results; then `|codes`, `|starts` and `|words` in that order, each read by the prefix `q` folded and, when the type
  has personal terms and `q` is longer than three characters, by its first three characters. Every row read is matched
  in memory against the card of its opened state (a personal term is matched whole there, never from the index). A
  read by the whole `q` stops once the type holds `limit + 1` distinct matching records, after at most 4 × (`limit` + 1)
  index rows per partition. A three-character read goes on to the end of its group, at most
  `GlobalSearch.PersonalBudget` = 1 000 index rows per type, because its keys do not order the records. The order of
  reading is the order of the tiers, so the records kept are of the best tiers; within a tier a whole-`q` read keeps
  them in the index's order (the folded text), so with more matches than `limit` they are not necessarily the first
  `limit` in title order (as lookups, paged-read-models L24).
- **Ranking.** Within a type: tier (`exact`, `prefix`, `word`), then the title (number order with `NumberTitle`, else
  the company's collation, `TextCollations.Company`, of the title as read now), then the record id (ordinal). The type
  shows its first `limit` hits; `more` is true when it held more than `limit`, or its budget ended before its ranges
  did. Groups: by their best hit's tier, then by entity name (ordinal).
- **The read.** `GET /search?q=&types=&limit=` and the MCP tool `search`, declared once in `ReadRoutes` with the input
  record `SearchReadInput(string Q, string? Types, int? Limit)` and the answer `SearchResponse(IReadOnlyList<SearchGroup>
  Groups)`, `SearchGroup(string Entity, IReadOnlyList<SearchHit> Hits, bool More)`, `SearchHit(string Id, string Title,
  string? Detail, string Match)` (`Match` one of `exact`, `prefix`, `word`; `Id` as `RecordLink.Of` gives it, the id
  `GET /records/{entity}/{id}` takes). `q`: trimmed, 2 to 100 characters. `types`: entities separated by commas, each
  a searchable type; absent: every searchable type the reader may read. `limit`: hits per type, 1 to 20, default 5.
- **Who sees what.** Behind the read check of every read (`IReadAccessPolicy.CheckRead`: a role in the named company).
  Each type is read only when its record type's read operation, if it has one, is permitted (decision 7). The answer
  passes the wire redactor like every read answer; the hit's title and detail are `[AgentVisible]` (decision 9).
- **UI metadata.** `records[]` gains `searchable` (true for a type with a search source); `describe_read` shows it.

## 1. What is indexed

The shipped search sources of this increment. "Personal" terms are those built from `[PersonalData]` members. Titles
and details are read from the current state at read time.

| Entity | Title | Detail | Code terms | Name terms |
| --- | --- | --- | --- | --- |
| `customer`, `vendor` | name | number · registration number | number; registration, VAT number, e-mail (personal); `Exact`: registration and VAT number through the party number index | name (personal) |
| `contact` | name | e-mail | e-mail, registration number (personal) | name (personal) |
| `resource` | name | — | — | name (personal) |
| `item` | number | description | number | description |
| `account` | number | name | number | name |
| `project` | code | name | code | name |
| `contract` | code | description | code | description |
| `opportunity` | name | stage | — | name |
| `sales-invoice`, `sales-credit-memo` | number (`NumberTitle`) | the customer's name as the document holds it | number | — |
| `purchase-invoice`, `purchase-credit-memo` | number (`NumberTitle`) | the vendor's name as the document holds it | number; the vendor's invoice / credit memo number | — |
| `sales-order`, `purchase-order` | number (`NumberTitle`) | the party's name | number | — |
| `sales-quote` | number (`NumberTitle`; drafts without a number are not indexed) | the customer's name | number | — |
| `production-order` | number (`NumberTitle`) | item number | number | — |
| `general-journal` | document number (`NumberTitle`) | — | document number | — |

Documents are found by their own identifiers, never by the party's name (decision 5). Not indexed, for anyone: records
of untrusted origin — inbox items, inbound e-invoices, bank statements, bank entries and import proposals — and every
`[UntrustedText]` member (decision 8); custom field values, line descriptions, notes, reasons and interaction texts.

| # | Given | When | Then |
| --- | --- | --- | --- |
| GS1 | Modules registering search sources | Build the catalog | Builds for a source whose entity is a record read on the same category. `ModuleCatalogException` for: an entity with no record read, or whose record read has another category; a second source for one entity; a version below 1; a module list index named `search.*` |
| GS2 | The shipped modules | `GET /contracts` | `records[].searchable` is true exactly for the entities of the table, false for every other record type; `describe_read` (kind `record`) shows the same |
| GS3 | Every shipped search source; a world where every `[PersonalData]` member holds a sentinel text (agent-redaction AR100 style) | Commit every shipped command that saves a searchable state; read every `search.*` index | No commit is refused `personal-data.in-list-index`; no entry holds four consecutive characters of a sentinel (case and marks ignored); every card's title, detail and terms read no `[UntrustedText]` member (architecture test over the cards, as AR100 over lookups) |
| GS4 | An inbox item *puit.pdf*, an inbound e-invoice from a seller *Puit Import OÜ* numbered PUIT-9, a bank entry with the counterparty *Puit Partner* | `q=puit` as the admin, a person on REST | No group for any of them (only C1 and PUIT-1, GS13); `types=inbox-item` is refused `search.unknown-type` (field `types`) |
| GS5 | C4 with a custom field value *Zebra*; SI-100 with a line description *Zebra stripes*; an interaction *Zebra call* | `q=zebra` | No groups |

## 2. Matching and ranking

| # | Given | When | Then |
| --- | --- | --- | --- |
| GS10 | The test data | `q=si-1` | One group `sales-invoice`: SI-1 (`exact`), SI-10, SI-100, SI-1023 (`prefix`, in number order); `more` false. Also with `q=SI-1`, `q=Si-1 ` (trimmed) |
| GS11 | The test data | `q=1023` | `sales-invoice`: SI-1023, `word` (the text from the word start `1023` of `SI-1023`) |
| GS12 | The test data | `q=pohja`; `q=PÕHJA`; `q=po`+U+0303+`hja` (decomposed); `q=hja` | `customer`: C2 *Pohja Kala AS*, then C1 *Põhja Puit OÜ*, both `prefix` (the Estonian collation puts Pohja before Põhja); the same twice more; no groups (`hja` starts no word) |
| GS13 | The test data | `q=puit` | First `item`: PUIT-1 (`prefix`: its number and its description start with PUIT); then `customer`: C1 (`word`). Groups by best tier |
| GS14 | The test data | `q=acme` | `customer`: C4 (`prefix`); `project`: WEB-1 *Acme web shop* (`prefix`); in that order (same tier, entity name order). SI-100 to C4 is not a hit (decision 5) |
| GS15 | The test data | `q=10000001`; `q=EE100000001`; `q=ee 100 000 001`; `q=1000000` | C1 `exact` (the party number index, through `Exact`); the same; the same (the party number index's comparison key); C1 `prefix` |
| GS16 | The test data | `q=48001010007`; `q=480` | C3 `exact`; C3 `prefix` — found by the three-character group `480` and matched in memory. On PostgreSQL no row of any table holds `48001010007` or its SHA-256 hex (personal-data PD76) |
| GS17 | The test data | `q=mari@example.com`; `q=example`; `q=mari` | C3 `exact`; C3 `word` (`@` and `.` split words); C3 `prefix` (name and e-mail) |
| GS18 | The test data | `q=a-1001`; `q=pi-7` | `purchase-invoice`: PI-7 `exact` (the vendor's invoice number) both times |
| GS19 | Customers *Acme 1* … *Acme 7* besides C4 | `q=acme&types=customer` with `limit` 5; 8; 20 | Acme 1 … Acme 5 (digits before letters in the collation; the whole group `ACM` is read, so these are the first five by name), `more` true; all eight, C4 *Acme OÜ* last, `more` false; the same |
| GS20 | 2 000 items D1 … D2000 whose descriptions are *Door 1* … *Door 2000*, and DOOR *Door, oak* | `q=door&types=item&limit=5` | DOOR first (`exact`), then four `prefix` hits; `more` true. An exact code match is never crowded out by other matches |
| GS21 | The test data | `types=customer,item&q=puit`; `types=item` | `item` and `customer` groups only; `item` only. Each entity named once is enough: `types=item,item` is the same as `types=item` |
| GS22 | — | `q` absent, blank or one character; 101 characters; `limit=0`, `21`, `x`; `types=widget`; `types=tax-period` (a record type without a search source); `types` given twice; an unknown parameter `sort=x` | 400 `search.query-too-short` (field `q`); 400 `search.query-too-long` (field `q`); 400 `query.invalid-paging` (field `limit`); 400 `search.unknown-type` (field `types`, the message lists the searchable types the caller may read) twice; 400 `query.repeated-filter` (field `types`); 400 `query.unknown-filter` (field `sort`) |
| GS23 | Random customers (names repeating in mixed case and with Estonian letters, legal and natural persons, numbers, registration and VAT numbers, e-mails), items, accounts and invoices | Any `q` of two to six characters from their texts, any `types` and `limit` | Against the oracle (every state's card matched in memory), while a type's matches stay within its budget: with at most `limit` matches the group is exactly those records in rank order, `more` false; with more, every hit matches, no record left out has a better tier than a hit, the hits are in rank order, `more` true; no group for a type without matches. The same answer twice, on the replayed kernel and on PostgreSQL (property) |

## 3. Permissions and leaks

| # | Given | When | Then |
| --- | --- | --- | --- |
| GS30 | The test data | `q=pohja` in A; in B | In A: C2 and C1 of A, never B's customer; in B: only B's *Põhja Puit OÜ*. Each hit's id opens in its own company with `GET /records/customer/{id}` |
| GS31 | The accountant (a role in A only) | `GET /search?q=pohja` naming B; naming no company | 403 `auth.not-permitted`; 400 `auth.company-required` (field `companyId`): the refusals of every read |
| GS32 | SECRET-1 *Puit secret* in A | `q=puit` as the accountant; as the admin | Accountant: exactly the groups of GS13, no `toy-secret` group. Admin: also `toy-secret` with SECRET-1 |
| GS33 | As GS32 | `q=puit&types=toy-secret,item` as the accountant | 403 with the code `CheckOperation` gives for `toy.read-secret` (as on GS34's doors, e.g. `auth.missing-scope`), field `types`; nothing else is answered |
| GS34 | As GS32 | The accountant: `GET /records/toy-secret/SECRET-1`, `GET /queries/toy.secret-list`, `GET /lookup/toy-secret?q=puit`; the admin the same | Accountant: each refused with the operation's refusal (403), whether or not SECRET-1 exists. Admin: 200. One gate per record type on every door (decision 7) |
| GS35 | The accountant; world 1 with no `toy-secret` record, world 2 with 1 000 records *Puit secret 1* … *1000* | `q=puit`, every `limit` | Byte-identical answers in both worlds: no group, no `more`, no count, no hint of the hidden type |
| GS36 | Random worlds as GS23 with `toy-secret` records; callers admin, accountant, the agent | Any search | Every hit opens: `GET /records/{entity}/{id}` by the same caller at the same state answers 200 (property). No hit is of a type the caller may not read, or of another company |
| GS37 | The test data and GS4's records | The agent over MCP: `search` with `q=puit`; the accountant over REST, the same | The same groups and hits (titles included: customer and item names are master data agents see, agent-redaction decision 3); no `X-Redacted-Fields`; neither finds GS4's records |
| GS38 | A archived (company-archive) | `q=pohja` in A | The same answer as before the archive (company-archive CA27: no read changes) |
| GS39 | The agent paused; the accountant's membership revoked | Search in A | Refused as every read is (`auth.no-membership`) |

## 4. Personal data and erasure

| # | Given | When | Then |
| --- | --- | --- | --- |
| GS40 | The test data | Read every entry of every `search.*` index (both kernels); on PostgreSQL every row of `list_index_entry` | No entry holds four consecutive characters of a sealed text of its state: C1's and C3's names, e-mails, registration and VAT numbers appear only as three-character prefixes. C1's registration and VAT numbers are found by the party number index's hashed rows (GS15), which hold no natural person's number (personal-data decision 12 (w)) |
| GS41 | C3 with nothing posted | `person-data.erase` C3 (by an administrator); then `q=mari`, `q=maa`, `q=48001010007`, `q=mari@example.com`, `q=c-0003` | In the erasing commit every `search.customer` entry of C3 goes (both kernels). None of the searches finds C3: a card whose title reads `[erased]` lists nowhere, and an erased personal term is dropped (decision 10) |
| GS42 | C3 with SI-5 posted and paid; retention running | `person-data.erase` C3; `q=si-5`; `q=mari` | C3 is gone as in GS41. SI-5 is still found by its number, its detail reads `[erased]` (as its record does); `q=mari` finds nothing |
| GS43 | C1 | `customer.update` renames it *Lõuna Puit OÜ*; in the same commit's aftermath `q=pohja`, `q=louna` | `pohja` finds only C2; `louna` finds C1 with its new title: read your writes, in the commit of the change |
| GS44 | C1 | `customer.update` `naturalPerson` true; `q=10000001` | C1 is still found (`exact`), now from its three-character group and matched in memory, not from the party number index, which no longer holds its numbers (PD77) |
| GS45 | — | Create natural-person customers named *Codes Starts* and *Words* | Accepted and searchable: the labels of the search partitions (`\|codes`, `\|starts`, and `\|words` as today) are masked before the kernel looks for a person's text in a partition (list-usability-2 section 4, extended) |
| GS46 | A search with `q=48001010007` | Read the host's log and traces of the request at every level the host writes | No `q` value: the search route's query string is never logged or traced; nothing about a search is stored (no history, no audit record) |

## 5. The index: commits, simulation, rebuilds, both kernels

| # | Given | When | Then |
| --- | --- | --- | --- |
| GS50 | — | Simulate `customer.create` *Zeta OÜ*; search `q=zeta`; execute it; search again | Nothing after the simulation; Zeta OÜ after the commit, in the commit's transaction (paged-read-models L2) |
| GS51 | — | A plan: `customer.create` *Zeta OÜ*, then a step that is refused | Nothing found; the plan wrote no entry |
| GS52 | Any committed history | In-memory `Replay()`; PostgreSQL `RebuildProjectionsAsync` | Every search answers exactly as before (replay = state) |
| GS53 | A PostgreSQL database built with the customer source at version 1 | Start with the source at version 2 (another card), or with a new kernel search layout version | `search.customer` is rebuilt from the stored states before the first read is served; answers equal the in-memory kernel's with version 2 |
| GS54 | A database of a version before this feature, with customers and invoices | Start | Every `search.*` index is built from the stored states at start; the first search finds everything |
| GS55 | — | Two `customer.create` commands committed at once (PostgreSQL) | Both commit and both are found (entries of different states do not conflict, L11) |
| GS56 | The same commands on both kernels | Every search of GS10–GS21 | Identical answers (property on PostgreSQL) |

## 6. The contract

| # | Given | When | Then |
| --- | --- | --- | --- |
| GS60 | The test data | `GET /search?q=si-1&limit=2` | 200 `{"groups":[{"entity":"sales-invoice","more":true,"hits":[{"id":"SI-1","title":"SI-1","detail":"Põhja Puit OÜ","match":"exact"},{"id":"SI-10","title":"SI-10","detail":"Põhja Puit OÜ","match":"prefix"}]}]}`; no paging headers |
| GS61 | The test data | The MCP `search` tool with `{q, types, limit}` and `GET /search` with the same values, the same caller | The same answer, refusals included (mcp-parity MP101 style). `tools/list` lists `search` after the other generic read tools; its input schema is generated from `SearchReadInput` |
| GS62 | — | Regenerate the contracts | `contracts/openapi.json` has `GET /search` (operation id `search`) with its refusals, generated from `ReadRoutes`; the web's generated types have `SearchResponse`; no hand-written copy of the contract anywhere |
| GS63 | A document numbered `2026/GJ 1` | `q=2026/gj` | `general-journal` hit id `2026/GJ 1` (unescaped, as `RecordLink.Of` gives it); `GET /records/general-journal/2026%2FGJ%201` opens it |

## 7. The palette

The palette keeps its local items (commands, views, companies, settings; explain-palette-et E29–E33 unchanged) and
adds the company's records below them.

| # | Given | When | Then |
| --- | --- | --- | --- |
| GS70 | The palette open in A | Type `p` and wait; then `o` and `h` within 200 ms of each other | No request for `p` (one character). One request, `GET /search?q=poh&limit=5` with A's `X-Company-Id`, 200 ms after the last key; none for `po` |
| GS71 | The test data, UI in English | Type `pohja` | After the local items, a heading *Customer* (the record type's label; et *Klient*), then *Pohja Kala AS* and *Põhja Puit OÜ*, each with its detail. Headings are not options |
| GS72 | GS71 | Arrow Down through the local items into the hits; Enter on *Põhja Puit OÜ*; or a click on it | The active option moves over local items and hits and skips headings; the palette closes and `/records/customer/{C1's id}` opens. Escape closes the palette as today |
| GS73 | The test data | Type `si-1023` | The `sales-invoice` group comes first, above the local items, because its best hit is `exact`; Enter opens SI-1023 |
| GS74 | GS19's customers | Type `acme` | Under *Customer*, five hits and an option *Show all matches in Customers* (et *Näita kõiki vasteid: Kliendid*), which opens the customer list view with `?q=acme`. Offered only when the group's `more` is true and a grid view of a query of that entity has search |
| GS75 | A slow answer for `po` and a fast one for `poh`; or the person switches company while a search runs | Both answers arrive | Only the answer to the current text in the current company is shown; an older one is dropped |
| GS76 | The search is pending; then fails (5xx, network); then finds nothing while no local item matches | — | Pending: a quiet line *Searching records…* (et *Otsin kirjeid…*) under the local items. Failure: *Records could not be searched.* (et *Kirjeid ei õnnestunud otsida.*); local items still work. Nothing at all: *No matches.* as today, shown only once the search has answered |
| GS77 | — | Open the palette | Placeholder *Type a command, view, company or record* (et *Sisesta käsk, vaade, ettevõte või kirje*) |
| GS78 | The accountant (GS32's world) | Type `puit` | No `toy-secret` heading: the web shows what the server answers and decides nothing itself |

## 8. Performance

Targets for one company with **100 000 parties** (70 000 customers, 20 000 vendors, 10 000 contacts) and
**1 000 000 documents** (sales invoices and credit memos, purchase invoices, orders, journals).

| # | Given | When | Then |
| --- | --- | --- | --- |
| GS80 | The in-memory kernel with a `CountingStateStore`; 20 000 customers sharing ten three-character name prefixes and 50 000 invoices | Every search of GS10–GS21 over all types, `limit` 5 and 20 | Per type at most 3 × 4 × (`limit` + 1) + `PersonalBudget` index rows and as many states, plus the `Exact` reads; the count does not grow with the number of records (the same bound at 2 000 customers and 5 000 invoices) |
| GS81 | PostgreSQL 17, the benchmark tool's company of the sizes above, warm, on the reference machine (a developer laptop as in `tools/local-ci.sh`) | 1 000 searches of each kind: an exact document number, a document number prefix, a code, a non-personal name word, a three-character party name, a longer party name in the largest prefix group, a registration number of a legal person | Server time p95 ≤ 150 ms for each kind but the longer party name, ≤ 400 ms for it; `sales.post-invoice` commit time grows by at most 10 % with the search indexes; the index adds at most 4 entries per document on average. A benchmark run by hand and reported in the PR, not a CI gate; GS80 is the gate |

## 9. Later: attachments and their content

Not in this increment. How it plugs in: an attachment's content is untrusted (design rule 7). The structured
extraction step (design doc, *Untrusted input*) returns typed fields only (document number, dates, amounts, the
sender's registration and VAT number); an `attachment` record type then gets a search source whose terms are those
typed fields (`Code` terms), exactly as in section 1, and its record read's gate applies. The free text of a PDF or OCR
is never indexed into anything an agent reads or decides on. Full-text search over that text for people would be a
separate, person-only index (agent-redaction decision 1) with its own erasure story (personal-data "Not in this
increment": stored files); it needs Villem's decision first.

## Invariants (property-tested)

- **No unreadable record.** Every hit opens with `GET /records/{entity}/{id}` for the same caller at the same state; no
  hit is of another company or of a type whose read the caller may not use (GS36).
- **No leak.** Two worlds that differ only in records the caller may not read give byte-identical answers, `more`
  included (GS35).
- **Deterministic.** The same committed state gives the same answer: twice, on the replayed kernel, on both kernels
  (GS23, GS52, GS56).
- **Oracle.** Within its budget each group equals the brute-force answer over the cards of the company's states (GS23).
- **Exact first.** A record whose non-personal `Code` term equals `q`, or that `Exact` finds, is always among its
  type's hits and before every `prefix` and `word` hit (GS20).
- **Personal data.** No search entry holds more than three characters of a sealed text of its state; after
  `person-data.erase` no search finds the erased party by any of its texts, on both kernels (GS40, GS41).
- **Untrusted text is never indexed.** No card reads an `[UntrustedText]` member (GS3, GS4).
- **Simulate writes no entry** (GS50, GS51).

## Decisions

1. **Reuse the list index; no new engine, no new table.** Search entries are list index entries (paged-read-models),
   derived from committed state by a pure function, written in the commit, rebuilt from stored states, the same on
   both kernels, with the bounded prefix reads lookups already use. Nothing new to run, license or trust.
2. **No PostgreSQL full-text search (`tsvector`) and no `pg_trgm` in this increment.** Three reasons: personal texts
   are sealed in state and may appear in an index only as three-character prefixes (personal-data decision 3), so a
   `tsvector` or trigram over names would put personal data back in plaintext; the in-memory kernel would have to
   imitate PostgreSQL's parser, dictionaries and ranking to give the same answers; and #327 already defines the match
   people get in every list (accent-insensitive word starts). The design doc's row says "PostgreSQL full-text
   search": open question 1. **No new dependency.**
3. **Tiers, not scores.** `exact`, `prefix`, `word`, then the title, then the id: a total, explainable order with no
   weights to tune, the same on both kernels. "Contains" in the issue is read as #327's word-start match; a match
   inside a word (`hja` in *Põhja*) is not offered (open question 3).
4. **Registration and VAT numbers of legal persons are found exactly through the party number index.** It already
   holds them as SHA-256 rows per company and leaves natural persons out (Villem, 2 Dec, personal-data 12 (w)); search
   reads a row, it adds no new hash. Natural persons' codes and every e-mail are found through their three-character
   group, matched in memory, so in a very large group they can be missed (open question 2).
5. **Documents are found by their own identifiers, not by the party's name.** Indexing names on a million documents
   would multiply three-character groups of personal data and fill every name search with documents; the party is
   one keystroke away and its record lists its documents. A document's detail shows the party's name, read at read
   time. Open question 4.
6. **A search source belongs to a record type.** Every hit is a record the reader can open, gated exactly as its
   record read; the type's label, the link and the gate come from one registration. Lists, views and commands are
   the palette's local items and are not searched on the server.
7. **One read gate per record type, on every door.** `RecordReadDefinition.ReadOperation` (string?, default null) names
   a route operation the reader needs, decided by `ICommandAccessPolicy.CheckOperation` / `PermitsOperation` as
   `reporting.read` and `attachment.upload` are. When set it gates the record read, the queries and the lookup of that
   entity and the type in search (GS34). Null keeps today's rule (any role in the company reads every record type), so
   no shipped type changes: today every record type is readable by every member, and the gate is how a later
   "read permissions on lists" (ui-permissions, not in that change) reaches search without a second rule. Without
   `types`, an unreadable type is left out silently; named in `types`, it is refused like reading one of its records,
   which tells the caller about the type (catalog metadata every caller sees), never about a record.
8. **Untrusted input is never indexed, for anyone.** A card may not read an `[UntrustedText]` member, and records of
   outside origin have no search source. One index for people and agents keeps the no-probing rule of agent-redaction
   decision 7 by construction; people find inbox items, e-invoices and bank entries in their own lists, which apply
   the redaction rules per reader. Design rule 7 holds without a reader check in search.
9. **Agents get exactly what people get, through the same gate.** Titles and details come only from visible members,
   so the redactor has nothing to hide and nothing is hidden per reader; an agent sees the hits its person would see
   over REST (GS37).
10. **An erased party leaves the index.** The erasing commit already rebuilds the list index entries of the states that
    hold the subject (personal-data decision 5); the kernel drops a card whose title reads `[erased]` and every personal
    term that does, so the party lists nowhere and documents that named it are still found by number.
11. **Results per type, `more` per type, no totals.** A count would cost a full read at a million documents and say
    nothing useful; `more` is computed only over what the caller may read in that company.
12. **A GET like the other reads, but its text is never logged.** `q` can be a person's name or personal code. The
    route follows the generic read routes (mcp-parity decision 3), and the host never logs or traces its query string
    and stores nothing about a search (GS46). The same exposure of `q` on `/queries` and `/lookup` is open question 6.
13. **Two characters, five per type.** One character matches almost everything; the palette shows five per type and
    a link to the full list. Agents may ask up to 20 per type and use the lists beyond that.
14. **Country-neutral.** The kernel knows terms, folds and tiers; numbers' comparison keys and collations come from
    the packs' existing slots (the party number index's key, `company.collation`). No country, format or authority is
    named in the core.

## Changes to other specs

None is edited by this PR; each change below is made by the PRs of #122 under this spec's approval.

- **mcp-parity decision 3:** the table of generic read routes gains `GET /search` · `search` ·
  `SearchReadInput(string Q, string? Types, int? Limit)` (eight routes instead of seven).
- **personal-data decision 3 / list-usability-2 section 4:** the kernel also masks the labels of its search indexes
  (`|codes`, `|starts`, and `|words` as today) before looking for a person's text (GS45).
- **paged-read-models "Not in this change":** full-text search is covered here.
- **explain-palette-et section 3:** the palette also shows records (section 7); E29–E33 are unchanged for local items.
- **agent-redaction AR100:** its sweep of lookup labels extends to search cards (GS3).

## Not in this increment

- Attachments' content, OCR and e-mail bodies (section 9).
- Records of untrusted origin (decision 8), custom field values, line descriptions, notes, reasons, interactions.
- Searching documents by party name (decision 5); order and contract references (`customerReference`,
  `vendorReference`, a contract's `reference`).
- Matches inside a word, typo tolerance on the server, several words in any order (the palette's local search keeps
  them for local items).
- Searching across companies; a search history; saved searches; natural-language search (design doc: with an AI key,
  later).
- Shipping any `ReadOperation` on a real record type (decision 7).

## Questions for Villem (with recommendations)

1. **The design doc says "PostgreSQL full-text search".** This spec uses the list index instead (decision 2): sealed
   personal data cannot be in a `tsvector`, and the in-memory kernel must answer the same. Recommend: accept, and change
   the row to "Search of records by codes, numbers and names (list index, accent-insensitive), respecting permissions,
   from the palette; attachments later" in a design-doc PR with your label.
2. **Exact search of personal codes at scale (security).** A natural person's personal code, every e-mail and phone
   number, and codes in a very large three-character group can be missed in a company of 100 000 parties (GS81 measures
   it). The fix is a keyed ("blind") index: an HMAC of the whole code with a key kept outside the tenant database, like
   the personal-data keys; erasure already rebuilds the entries. It is a security choice. Recommend: a follow-up issue
   for the keyed index, shared with the IBAN index personal-data defers to increment 2.
3. **Matching inside words and typos.** `pg_trgm` (PostgreSQL licence) could find `hja` in *Põhja* and tolerate typos,
   but only on terms that are not personal, and the in-memory kernel would need its own trigram code to answer the
   same. Recommend: not now; the palette's local search already forgives typos for commands and views.
4. **Documents by party name.** Recommend: no (decision 5). Alternative: index the party's three-character prefix on
   every document, at about one more entry per word of the name per document.
5. **Which record types get a read operation.** None in this increment (decision 7). Recommend: decide with the
   "read permissions on lists" follow-up of ui-permissions, for example payroll-like resources or bank accounts.
6. **The search text in URLs.** `q` of `/queries` and `/lookup` is in the URL too and may reach logs and proxies.
   Recommend: a follow-up that keeps every read route's query string out of the host's logs and traces, as GS46 does for
   `/search`.
