# Global search (#122)

**Goal.** A person presses Ctrl+K, types `si-1023`, `pohja`, `10000001` or `mari@example.com`, and the palette shows the
matching records of the company, grouped by type (customers, invoices, items, …), the best matches first; Enter opens
the record. An agent asks the same question through one MCP tool, `search`. Search never returns a record the reader
cannot read, and never lets a reader learn that such a record exists. It is built on the kernel's list index (the
machinery of paged-read-models and #327), so it is deterministic, rebuilt from committed state, the same on the
in-memory and the PostgreSQL kernel, accent-insensitive and country-neutral. Attachments' content is a later increment
(section 9).

## For Villem

Two points are yours to decide; the orchestrator recommends accepting both.

1. **Not PostgreSQL full-text search.** The design doc's row says "Full-text search across records and attachments
   (PostgreSQL full-text search)". Names, registration numbers and e-mails of customers, vendors and contacts are sealed
   personal data: an index may hold at most three characters of them (personal-data decision 3), so a PostgreSQL
   `tsvector` or trigram index over names would put them back in plaintext, and the in-memory kernel could not give
   the same answers. This spec searches the kernel's list index instead (decision 2). If you accept, the design doc
   row changes in a design-doc PR with your label (open question 1).
2. **An amendment to personal-data decision 3** (decision 3 here). The kernel refuses any list index entry that
   contains four characters of a sealed text of its state. For the search indexes it would refuse ordinary commands:
   a customer numbered POHJAPUIT named *Põhja Puit OÜ*, or a vendor invoice no. 10111 from a vendor whose postal code
   is 10111. For `search.*` indexes only, the check skips the keys built from terms the module declares not personal;
   such a term must come from a member that is not sealed (already plaintext in the stored state), and a test with
   sentinel texts in every sealed member proves that each shipped module declares its terms correctly (GS3).

**Status.** Draft by the orchestrator's spec agent, 14 Dec 2026, revised the same day after `code-reviewer`'s spec
review (1 blocker, 5 majors, 16 minors, all applied), for Villem's approval (`villem-approved`). Decisions by the
orchestrator under the delegation of 5 Nov, to be logged on #194 with this spec's PR, except the two points above.

**Issues.** #122 (depends on #54, #47). Related: #752 (the zero-padded number keys of today's document indexes can
be refused by the same check; not changed here).

**Design doc.** Main tab, *UI and UX*: "Palette (Ctrl+K). Structured search over records, views, commands and settings
that needs no AI." Platform features: "Global search" (Proposed). Design rules 7 (untrusted input stays out of
decisions) and 8 (country-neutral core); personal data (`docs/specs/slice-4/personal-data.md` decision 3); agent
redaction (`docs/specs/agent-redaction.md` decisions 1 and 7).

Notation as in `docs/specs/slice-1.md`: **Given** state or commands · **When** a read, a command or an action in the web
app · **Then** the answer, rows, what the person sees, or a typed error (`code`, field). A search is a read: it writes
nothing and has no simulation of its own; the commands that change what it finds are simulated as always (GS51).
Labels are given en / et. Each scenario carries its increment (A–D, below).

## Increments

The work is four increments, each its own PR (or PRs) with its tests first. This spec approves A, B and C; D is
specified later.

| Increment | What | Scenarios |
| --- | --- | --- |
| **A** | Kernel and contract: `SearchDefinition`, the `search.*` indexes and the personal-data mask (decision 3), `GlobalSearch`, `GET /search` and the MCP tool, the readability seam (decision 7), and the customer and vendor sources | GS1–GS3, GS6–GS8, GS12, GS15–GS17, GS19–GS29, GS30–GS39, GS40, GS41, GS43–GS46, GS50–GS57, GS60–GS62, GS80, GS81 (parties) |
| **B** | The other module sources of section 1 | GS2 (whole table), GS3 (new sources), GS4, GS5, GS9, GS10, GS11, GS13, GS14, GS18, GS42, GS63, GS81 (all) |
| **C** | The web palette | GS70–GS78 |
| **D** | A real per-type read gate, with the ui-permissions follow-up "read permissions on lists" | Not in this spec (open question 5) |

**Test data.** Company **A** (country EE, the Estonian pack, every shipped module) and company **B** of the same tenant.
In A: customers **C1** *Põhja Puit OÜ* (number C-0001, registration 10000001, VAT EE100000001, e-mail
info@pohjapuit.ee; a legal person), **C2** *Pohja Kala AS* (C-0002), **C3** *Mari Maasikas* (C-0003, `naturalPerson`
true, registration 48001010007, e-mail mari@example.com), **C4** *Acme OÜ* (C-0004); vendor **V1** *Tarnija AS*
(V-0001, postal code 10111). Increment B adds: items **DOOR** *Door, oak* and **PUIT-1** *Puitlaud*; accounts 1000
*Cash*, 3000 *Revenue*; project WEB-1 *Acme web shop*; posted sales invoices SI-1 and SI-10 to C1, SI-100 to C4,
SI-1023 to C2; purchase invoice PI-7 from V1 with vendor invoice no. *A-1001*. In B: a customer *Põhja Puit OÜ* of
its own. Readers: **admin** (every command, every company), **accountant** (the bookkeeping set, company A only), the
dev **agent** acting for the accountant.

Kernel scenarios use a **toy module** with two record types and their sources: **`toy-part`** (category `toy.part`,
state `(Code, Name, [PersonalData] OwnerName?, [PersonalData] PostalCode?)`; title the code, detail the name; terms
the code (`Code`), the name (`Name`) and the owner's name (`Name`, personal)) with parts P-1, P-10, P-100 *Puit
plank*; and **`toy-secret`** (category `toy.secret`, the same card shape) with SECRET-1 *Puit secret*. Tests inject the
readability predicate (decision 7); "a reader who may not read `toy-secret`" means a predicate false for it.

## Model

- **A search source** is declared per record type by the module that owns it: `IModuleBuilder.Search(definition)`
  with `SearchDefinition.For<TState>(entity, category, version, card)` (signatures below). The entity must be a record
  type registered with `RecordRead` on the same category, so every hit opens a record. `card` is a pure function
  `(StreamId, TState) → SearchCard?` (null: the state is not searchable, e.g. a draft without a number):
  - `SearchCard(Title, Detail, Terms)`: the title and detail are shown only; only the terms are searched.
  - `SearchTerm(Text, Kind, Personal)`. `Kind` is `Code` (an identifier the reader may type whole: a number, a code, a
    registration or VAT number, an e-mail address, a vendor's invoice number) or `Name` (words: a name, a description).
    `Personal` is true for a term built from a `[PersonalData]` member, and must be: a term declared not personal must
    come from a member that is not sealed (decision 3, GS3).
  - `NumberTitle`: the title is a document number, so hits of one tier are in number order (`ListKeys.Number`: SI-9
    before SI-10) rather than in the company's collation.
  - `Exact` (optional): the module's own exact match for codes the index may not hold whole (decision 5): customers and
    vendors read their party number index. The kernel keeps only the streams it returns that are of the source's
    category and of the scope's company (`{company}:` key prefix), and opens at most `limit + 1` of them.
  Partner (WebAssembly) record types have no search source in this increment.
- **Folding and length.** Every text is folded with `ListKeys.SearchFold` (marks off, upper-cased invariant).
  "Three characters" means the first three runes (Unicode scalar values) of the folded text. The search text `q` is
  trimmed and folded (`ListKeys.SearchText`); its length, 2 to 100, is counted in runes after folding.
- **The index** is a kernel-owned list index per searchable type, named `search.{entity}` (the `search.` prefix is
  reserved for the kernel; ADR 0015 amended), over the type's category, written in the commit transaction of every
  change of a state like any list index (paged-read-models L2–L11). Its entries, from the card, in three partitions of
  the company:
  - `{company}|codes`: the folded whole text (cut at `ListKeys.MaxText`) of each `Code` term that is not personal;
  - `{company}|starts`: the folded whole text of each term that is not personal, and the first three runes of each
    personal term;
  - `{company}|words`: the folded text from each word start after the first (words split at spaces and punctuation, as
    `ListKeys.SearchKeys`) of each term; for a personal term, the first three runes of each.
  The kernel drops duplicate entries of one state (the same partition and key) before writing, so two terms with the
  same text never make an invalid entry (L8). The index's definition version is `GlobalSearch.LayoutVersion × 1000 +
  version`; a change of either part rebuilds it from the stored states on the next start (ADR 0015 item 4). Keys are
  folded, not collated, so no collation fingerprint applies.
- **Matching** (the list search of LU10 and #327, unchanged): a term matches when it, or the text from one of its word
  starts, starts with `q` (both folded). Each match has a **tier** (`SearchMatch`): `Exact` — a `Code` term equals `q`
  (or `Exact` found the record); `Prefix` — a term starts with `q`; `Word` — only the text from a word start inside a
  term does.
- **Reading one type** (`GlobalSearch.SearchAsync`, Kernel.Abstractions, the same code on both kernels). Every row read
  is matched in memory against the card of its opened state; a personal term is matched whole there, never from the
  index.
  - **A type without personal terms:** the `Exact` streams, then `|codes`, `|starts` and `|words` read by the prefix
    `q`, in that order (the order of the tiers). It stops once it holds `limit + 1` distinct matching records, after at
    most 4 × (`limit` + 1) index rows per partition. Within a tier the records kept are in the index's order (the
    folded text), so with more matches than `limit` they are not necessarily the first `limit` in title order (as
    lookups, paged-read-models L24).
  - **A type with personal terms:** the same reads by the prefix `q`, and always the three-character reads: in
    `|starts` and `|words`, the keys starting with the first three runes of `q` (all of `q` when shorter) and, when `q`
    has several words, with the first three runes of each later word (**the later words are read otherwise, each with its own
    rows: errata 1 and 9 replace this read**). The three-character reads go on to the end of
    their keys, at most `GlobalSearch.PersonalBudget` = 1 000 index rows per type in all. Everything read is ranked
    and the first `limit` kept, so within the budget the hits are exactly the best `limit` (GS19, GS23).
- **Ranking.** Within a type: tier, then the title (number order with `NumberTitle`, else the company's collation
  `TextCollations.Company` of the title as read now), then the record id (ordinal). `more` is true when the type held
  more than `limit` matches, or a read stopped at its bound before its keys ended. Groups: by their best hit's tier,
  then by entity name (ordinal). This is the display order of a read, not a decision rule of the company, so it has no
  rule slot (ADR 0041 is about business decisions).
- **The read.** `GET /search?q=&types=&limit=` and the MCP tool `search`, declared once in `ReadRoutes` with
  `SearchReadInput` and answered with `SearchResponse` (signatures below). `types`: entities separated by commas; absent:
  every searchable type the reader may read. `limit`: hits per type, 1 to 20, default 5. A hit's `id` is
  `RecordLink.Of`'s, the id `GET /records/{entity}/{id}` takes.
- **Who sees what.** Behind the read check of every read (`IReadAccessPolicy.CheckRead`: a role in the named company).
  Each type is read only when the readability predicate allows it (decision 7). The answer passes the wire redactor
  like every read answer; a hit's title and detail are `[AgentVisible]` (decision 9).
- **UI metadata.** `records[]` gains `searchable` (true for a type with a search source); `describe_read` shows it.

## Public signatures

```csharp
// NewDay.Kernel.Abstractions (namespace NewDay.Kernel), Search.cs
public enum SearchTermKind { Code, Name }
public sealed record SearchTerm(string Text, SearchTermKind Kind, bool Personal = false);
public sealed record SearchCard(string Title, string? Detail, IReadOnlyList<SearchTerm> Terms);
public enum SearchMatch { Exact, Prefix, Word }   // on the wire "exact", "prefix", "word"

public sealed record SearchDefinition
{
    public static SearchDefinition For<TState>(string entity, string category, int version, Func<StreamId, TState, SearchCard?> card)
        where TState : class;                      // ArgumentException: malformed entity, blank category, version < 1
    public string Entity { get; }
    public string Category { get; }
    public int Version { get; }
    public bool NumberTitle { get; init; }
    public Func<ReadScope, string, CancellationToken, Task<IReadOnlyList<StreamId>>>? Exact { get; init; }
    public SearchCard? CardOf(StreamId stream, object state);
}

// IModuleBuilder (Modules.cs); ModuleCatalog gains IReadOnlyList<SearchDefinition> Searches.
IModuleBuilder Search(SearchDefinition definition);

public sealed record SearchRequest(string Text, IReadOnlyList<string>? Types, int Limit);
public sealed record SearchHitResult(StreamId Stream, string Id, string Title, string? Detail, SearchMatch Match);
public sealed record SearchGroupResult(string Entity, IReadOnlyList<SearchHitResult> Hits, bool More);
public sealed record SearchResult(IReadOnlyList<SearchGroupResult> Groups);

public static class GlobalSearch
{
    public const int LayoutVersion = 1;
    public const int PersonalBudget = 1000;
    public const int WordBudget = 500;             // rows of each later word's group (erratum 1)
    public const int WordGroups = 4;               // the most later words' groups read (erratum 1)
    public const int MinLength = 2, MaxLength = 100, DefaultLimit = 5, MaxLimit = 20;

    /// Refuses with QueryRefusedException(TypedError) carrying a SearchErrorCodes code.
    public static Task<SearchResult> SearchAsync(
        ReadScope scope, IReadOnlyList<SearchDefinition> sources, IReadOnlyList<RecordReadDefinition> records,
        SearchRequest request, Func<string, bool> readable, CancellationToken cancellationToken = default);
}

public static class SearchErrorCodes
{
    public const string QueryTooShort = "search.query-too-short";
    public const string QueryTooLong = "search.query-too-long";
    public const string UnknownType = "search.unknown-type";
}

// NewDay.Contracts
public interface ISearchTypeAccess { bool MaySearch(Caller caller, string entity); } // shipped: AllSearchTypesReadable (true)
public sealed record SearchReadInput(string Q, string? Types, int? Limit);
public sealed record SearchResponse(IReadOnlyList<SearchGroup> Groups);
public sealed record SearchGroup(string Entity, IReadOnlyList<SearchHit> Hits, bool More);
public sealed record SearchHit(string Id, string Title, string? Detail, SearchMatch Match);
```

## 1. What is indexed

Titles and details are read from the current state at read time. "(personal)" marks terms built from `[PersonalData]`
members.

| Entity | Title | Detail | Code terms | Name terms | Inc. |
| --- | --- | --- | --- | --- | --- |
| `customer`, `vendor` | `Name` | `Number` · `RegistrationNumber` | `Number`; `RegistrationNumber`, `VatNumber`, `Email` (personal); `Exact`: registration and VAT number through the party number index | `Name` (personal) | A |
| `contact` | `Name` | `Email` | `Email`, `RegistrationNumber` (personal) | `Name` (personal) | B |
| `resource` | `Name` | — | — | `Name` (personal) | B |
| `item` | `No` | `Description` | `No` | `Description` | B |
| `account` | `No` | `Name` | `No` | `Name` | B |
| `project` | `ProjectCode` | `Name` | `ProjectCode` | `Name` | B |
| `contract` | `Code` | `Description` | `Code` | `Description` | B |
| `opportunity` | `Name` | `Stage` | — | `Name` | B |
| `sales-invoice` | `Invoice.No` (`NumberTitle`) | `Invoice.CustomerName` (the name the document holds) | `Invoice.No` | — | B |
| `sales-credit-memo` | `CreditMemo.No` (`NumberTitle`) | `CreditMemo.CustomerName` | `CreditMemo.No` | — | B |
| `purchase-invoice` | `Invoice.No` (`NumberTitle`) | `Invoice.VendorName` | `Invoice.No`, `Invoice.VendorInvoiceNo` | — | B |
| `purchase-credit-memo` | `CreditMemo.No` (`NumberTitle`) | `CreditMemo.VendorName` | `CreditMemo.No`, `CreditMemo.VendorCreditMemoNo` | — | B |
| `sales-order`, `purchase-order` | `No` (`NumberTitle`) | `OrderDate` (yyyy-MM-dd; the state names the party only by id) | `No` | — | B |
| `sales-quote` | `No` (`NumberTitle`; a draft without a number is not indexed) | `CustomerName` | `No` | — | B |
| `production-order` | `No` (`NumberTitle`) | `ItemNo` | `No` | — | B |
| `general-journal` | `Journal.No` (`NumberTitle`) | — | `Journal.No` | — | B |

The test author checks each row against its state type (`CustomerState`, `SalesInvoiceState.Invoice`, …); a member
that does not exist is a spec error to report, not to work around. Documents are found by their own identifiers,
never by the party's name (decision 6). Not indexed, for anyone: records of untrusted origin — inbox items, inbound
e-invoices, bank statements, bank entries and import proposals — and every `[UntrustedText]` member (decision 8);
custom field values, line descriptions, notes, reasons, interaction texts and partner records.

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS1 | A | Modules registering search sources | Build the catalog | Builds for a source whose entity is a record read on the same category. `ModuleCatalogException` for: an entity with no record read, or whose record read has another category; a second source for one entity; a module list index named `search.*` (`SearchDefinition.For` already refuses a version below 1) |
| GS2 | A, B | The shipped modules | `GET /contracts` | `records[].searchable` is true exactly for the entities of the table that are shipped (after A: `customer`, `vendor`; after B: all), false for every other record type; `describe_read` (kind `record`) shows the same |
| GS3 | A, B | Every shipped search source; a world where every `[PersonalData]` member of every searchable state holds a sentinel text, some with letters and some without (a postal code, a phone number) | Commit every shipped command that saves a searchable state; read every `search.*` index | No commit is refused `personal-data.in-list-index`. No entry holds four consecutive runes of a sentinel with letters, nor a whole letterless sentinel, compared folded (case and marks ignored): so no term declared not personal reads a sealed member. Every card's title, detail and terms read no `[UntrustedText]` member (architecture test over the cards, as AR100 over lookups) |
| GS4 | B | An inbox item *puit.pdf*, an inbound e-invoice from a seller *Puit Import OÜ* numbered PUIT-9, a bank entry with the counterparty *Puit Partner* | `q=puit` as the admin, a person on REST | No group for any of them (only GS13's); `types=inbox-item` is refused `search.unknown-type` (field `types`) |
| GS5 | B | C4 with a custom field value *Zebra*; SI-100 with a line description *Zebra stripes*; an interaction *Zebra call* | `q=zebra` | No groups |

### The personal-data check of search entries (decision 3)

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS6 | A | — | `customer.create` *Põhja Puit OÜ* with number POHJAPUIT; then `q=pohjapuit` | Accepted on both kernels (without decision 3 the key `POHJAPUIT` would hold the sealed window `PUIT` and the command would be refused); found, `exact` |
| GS7 | A | A toy part P-7 with code 10111 and the personal postal code 10111 | Commit it; `q=10111` | Accepted on both kernels; found, `exact` |
| GS8 | A | A toy source whose card wrongly declares the sealed `OwnerName` not personal | Commit a part with owner *Mari Maasikas* | Accepted: the mask skips the keys of terms declared not personal, so the run-time check is not the guard for declarations. GS3's sentinel sweep, run over this source, fails: that sweep is the guard (decision 3) |
| GS9 | B | V1 (postal code 10111) | `purchase.post-invoice` with vendor invoice no. 10111; `q=10111` | Accepted on both kernels; PI found, `exact` |

## 2. Matching and ranking

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS10 | B | The test data | `q=si-1` | One group `sales-invoice`: SI-1 (`exact`), SI-10, SI-100, SI-1023 (`prefix`, in number order); `more` false. Also with `q=SI-1`, `q=Si-1 ` (trimmed) |
| GS11 | B | The test data | `q=1023` | `sales-invoice`: SI-1023, `word` (the word start `1023` of `SI-1023`) |
| GS12 | A | The test data | `q=pohja`; `q=PÕHJA`; `q=po`+U+0303+`hja` (decomposed); `q=hja` | `customer`: C2 *Pohja Kala AS*, then C1 *Põhja Puit OÜ*, both `prefix` (the Estonian collation puts Pohja before Põhja); the same twice more; no groups (`hja` starts no word) |
| GS13 | B | The test data | `q=puit` | First `item`: PUIT-1 (`prefix`: its number and description start with PUIT); then `customer`: C1 (`word`). Groups by best tier |
| GS14 | B | The test data | `q=acme` | `customer`: C4 (`prefix`); `project`: WEB-1 *Acme web shop* (`prefix`); in that order (same tier, entity name order). SI-100 to C4 is not a hit (decision 6) |
| GS15 | A | The test data | `q=10000001`; `q=EE100000001`; `q=ee 100 000 001`; `q=1000000` | C1 `exact` (the party number index, through `Exact`); the same; the same (the party number index's comparison key drops spaces, `.`, `-` and `/`); C1 `prefix` (three-character group `100`, matched in memory) |
| GS16 | A | The test data | `q=48001010007`; `q=480` | C3 `exact`; C3 `prefix` — both from the three-character group `480`, matched in memory. On PostgreSQL no row of any table holds `48001010007` or its SHA-256 hex (personal-data PD76) |
| GS17 | A | The test data | `q=mari@example.com`; `q=example`; `q=mari`; `q=tarnija`; `q=v-0001` | C3 `exact`; C3 `word` (`@` and `.` split words); C3 `prefix` (name and e-mail); `vendor`: V1 `prefix`; V1 `exact` |
| GS18 | B | The test data | `q=a-1001`; `q=pi-7` | `purchase-invoice`: PI-7 `exact` (the vendor's invoice number) both times |
| GS19 | A | Customers *Acme 1* … *Acme 7* besides C4 | `q=acme&types=customer` with `limit` 5; 8; 20 | Acme 1 … Acme 5 (digits before letters in the collation; the whole group `ACM` is read and ranked), `more` true; all eight, C4 *Acme OÜ* last, `more` false; the same |
| GS20 | A | 2 000 toy parts D1 … D2000 named *Door 1* … *Door 2000*, and a part with the code DOOR | `q=door&types=toy-part&limit=5` | DOOR first (`exact`), then four `prefix` hits; `more` true |
| GS21 | A | Toy parts and the test data | `types=customer,toy-part&q=puit`; `types=toy-part`; `types=toy-part,toy-part` | `customer` and `toy-part` groups only; `toy-part` only; the same as `types=toy-part` |
| GS22 | A | — | `q` absent, blank or one rune after folding; 101 runes; `limit=0`, `21`, `x`; `types=widget`; a record type without a search source; `types` given twice; an unknown parameter `sort=x` | 400 `search.query-too-short` (field `q`); 400 `search.query-too-long` (field `q`); 400 `query.invalid-paging` (field `limit`); 400 `search.unknown-type` (field `types`; the message lists the searchable types the reader may read) twice; 400 `query.repeated-filter` (field `types`); 400 `query.unknown-filter` (field `sort`) |
| GS23 | A | Random customers (names repeating in mixed case and with Estonian letters, legal and natural persons, numbers, registration and VAT numbers, e-mails) and toy parts; the world kept **within budget**: the three-character keys any search reads hold at most `PersonalBudget` rows in all, and for a type without personal terms no prefix of `q` matches more than `limit` records under one partition | Any `q` of two to six runes from their texts, any `types` and `limit` | Each group equals the oracle (every state's card matched in memory, ranked by tier, title order and id): its first `limit` records, `more` exactly when it has more; no group for a type without matches. The same answer twice, on the replayed kernel and on PostgreSQL (property) |
| GS24 | A | A source whose `Exact` returns a stream of another category, a stream of company B, and 50 streams of its own | `q` matching, `limit` 5 | The foreign streams are ignored; at most 6 of the 50 are opened (`CountingStateStore`) |
| GS25 | A | 1 200 customers *Kala 1 OÜ* … *Kala 1200 OÜ*, then *Kala Zulu OÜ* and *Kala Puit Zebra AS*, whose ids sort after all of them; no numbers, codes or e-mails | `q=kala zulu`; `q=kala zu`; `q=kala puit zebra`; `types=customer`, `limit` 5 | *Kala Zulu OÜ* `prefix`, `more` false; the same; *Kala Puit Zebra AS* `prefix`, `more` false. The group `KAL` runs out of its 1 000 rows; `ZUL`, `ZU` and `PUI` are finished (erratum 1) |
| GS26 | A | 1 200 customers *Kala 1 Puit* … *Kala 1200 Puit*, then *Kala Puitmaja* and *Kala Puitmaja Zulu*, whose ids sort after all of them | `q=kala puitmaja`; `q=kala puitmaja zulu` | `customer` with no hits and `more` true: `KAL` and `PUI` are both larger than their budgets; *Kala Puitmaja Zulu* `prefix`, `more` false: the group `ZUL` is finished, after `PUI` was not |
| GS27 | A | 1 200 customers *Kala 1* … *Kala 1200*, then *Kalamaja*, whose id sorts after all of them | `q=kalamaja` | `customer` with no hits and `more` true: one word has no later group, and a longer text reads the same group |
| GS28 | A | 1 200 customers named *Kala 1* …, numbered C-0001 … C-1200 | `q=c-0007` with `limit` 5 and 20; `q=c-000` with 20; `q=c-000` with 5 | *Kala 7* `exact`, `more` false, though 999 numbers start with `C-0` (erratum 9); *Kala 1* … *Kala 9*, `more` false; *Kala 1* … *Kala 5*, `more` true (nine match). The first three read at most 3 × 4 × (`limit` + 1) + 500 index rows |
| GS29 | A | As GS28 | `q=c-0000`; `q=c-1201` | No group: the number does not exist, and the answer says so instead of `more` true |

## 3. Permissions and leaks

Proved through the readability predicate the search core takes (decision 7). Until increment D every member of a
company may read every record type, as for `GET /records` today, so the shipped seam allows every type.

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS30 | A | The test data | `q=pohja` in A; in B | In A: C2 and C1 of A, never B's customer; in B: only B's *Põhja Puit OÜ*. Each hit's id opens in its own company with `GET /records/customer/{id}` |
| GS31 | A | The accountant (a role in A only) | `GET /search?q=pohja` naming B; naming no company | 403 `auth.not-permitted`; 400 `auth.company-required` (field `companyId`): the refusals of every read |
| GS32 | A | SECRET-1 and P-1 *Puit plank* | `q=puit` by a reader who may not read `toy-secret`; by one who may | First: `toy-part` only. Second: `toy-part` and `toy-secret` |
| GS33 | A | As GS32 | `q=puit&types=toy-secret,toy-part` by the reader who may not read `toy-secret`; the same with `types=no-such-type,toy-part` | Both refused 400 `search.unknown-type` (field `types`) with the same message: a type the reader may not read is answered exactly as a type that does not exist |
| GS34 | A | The reader who may not read `toy-secret`; world 1 with no `toy-secret` record, world 2 with 1 000 records *Puit secret 1* … *1000* | `q=puit`, every `limit`, with and without `types` | Byte-identical answers in both worlds: no group, no `more`, no count, no hint |
| GS35 | A | Random worlds as GS23 with `toy-secret` records; random predicates | Any search | No hit of a type the predicate refuses or of another company; every hit opens: the type's `RecordReadDefinition.Read` in the same scope returns the record (property). Over REST with the shipped seam: `GET /records/{entity}/{id}` by the same caller answers 200 |
| GS36 | A | The shipped seam (`AllSearchTypesReadable`) | Resolve `ISearchTypeAccess` on the host | It allows every searchable type; a host may replace it (increment D replaces it with the real gate) |
| GS37 | A | The test data | The agent over MCP: `search` with `q=pohja`; the accountant over REST, the same | The same groups and hits, titles included (customer names are master data agents see, agent-redaction decision 3); no `X-Redacted-Fields` |
| GS38 | A | A archived (company-archive) | `q=pohja` in A | The same answer as before the archive (company-archive CA27: no read changes) |
| GS39 | A | The agent paused; the accountant's membership revoked | Search in A | Refused as every read is (`auth.no-membership`) |

## 4. Personal data, erasure and logs

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS40 | A | The test data | Read every entry of `search.customer` and `search.vendor` (both kernels); on PostgreSQL every row of `list_index_entry` | Personal terms appear only as three-rune prefixes. C1's registration and VAT numbers are found by the party number index's hashed rows (GS15), which hold no natural person's number (personal-data decision 12 (w)) |
| GS41 | A | C3 with nothing posted | `person-data.erase` C3 (by an administrator); then `q=mari`, `q=maa`, `q=48001010007`, `q=mari@example.com`, `q=c-0003` | In the erasing commit every `search.customer` entry of C3 goes (both kernels). None of the searches finds C3: a card whose title reads `[erased]` lists nowhere, and an erased personal term is dropped (decision 10) |
| GS42 | B | C3 with SI-5 posted and paid; retention running | `person-data.erase` C3; `q=si-5`; `q=mari` | C3 is gone as in GS41. SI-5 is still found by its number, its detail reads `[erased]` (as its record does); `q=mari` finds nothing |
| GS43 | A | C1 without its e-mail address (erratum 5) | `customer.update` renames it *Lõuna Puit OÜ*; then `q=pohja`, `q=louna` | `pohja` finds only C2; `louna` finds C1 with its new title: read your writes, from the commit of the change |
| GS44 | A | C1 | `customer.update` `naturalPerson` true; `q=10000001` | C1 is still found (`exact`), now from its three-character group, not from the party number index, which no longer holds its numbers (PD77) |
| GS45 | A | — | Create natural-person customers named *Codes Starts* and *Words* | Accepted and searchable: the labels of the search partitions (`\|codes`, `\|starts`, and `\|words` as today) are masked before the kernel looks for a person's text in a partition |
| GS46 | A | A search with `q=48001010007` over REST | Read the host's log output at every level (through the host's logger factory) and the trace of the request (the ASP.NET Core instrumentation's activity) | No log message or structured value holds `48001010007`: the host's redacting logger factory (`LogRedaction`, which already masks invite link keys) also masks the value of `q` on read routes. The trace's `url.query` holds no `q` value: `NewDay.ServiceDefaults` redacts it in the ASP.NET Core instrumentation's request enrichment, whatever the instrumentation's own default. Nothing about a search is stored (no history, no audit record). A test checks both |

## 5. The index: commits, simulation, rebuilds, both kernels

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS50 | A | — | Simulate `customer.create` *Zeta OÜ*; search `q=zeta`; execute it; search again | Nothing after the simulation; Zeta OÜ after the commit, written in the commit's transaction (paged-read-models L2) |
| GS51 | A | — | A plan: `customer.create` *Zeta OÜ*, then a step that is refused | Nothing found; the plan wrote no entry |
| GS52 | A | Any committed history | In-memory `Replay()`; PostgreSQL `RebuildProjectionsAsync` | Every search answers exactly as before (replay = state) |
| GS53 | A | A PostgreSQL database built with the customer source at version 1 | Start with the source at version 2 (another card), or with another `LayoutVersion` | `search.customer` is rebuilt from the stored states before the first read is served (its definition version `LayoutVersion × 1000 + version` changed); answers equal the in-memory kernel's |
| GS54 | A | A database of a version before this feature, with customers and vendors | Start | Every `search.*` index is built from the stored states at start; the first search finds everything |
| GS55 | A | — | Two `customer.create` commands committed at once (PostgreSQL) | Both commit and both are found (entries of different states do not conflict, L11) |
| GS56 | A | A customer whose number and registration number are both `10000001`; a part whose code and name are both *DOOR* | Commit; rebuild | Accepted, one entry per partition and key (the kernel deduplicates); each found once |
| GS57 | A | A toy source with `PersonalTerms` false whose card returns a personal term (errata 3 and 6), and a database holding such a state | Commit a new such state; start (rebuild) | The commit is refused `personal-data.in-list-index` as for any list index. At start the state's entries are not written to that index and the state is left out of it; one error naming the index and the stream (no text) is logged; start goes on and every other state is listed (decision 3) |

## 6. The contract

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS60 | A | Toy parts P-1, P-10, P-100 *Puit plank* | `GET /search?q=p-1&limit=2` | 200 `{"groups":[{"entity":"toy-part","hits":[{"id":"P-1","title":"P-1","detail":"Puit plank","match":"exact"},{"id":"P-10","title":"P-10","detail":"Puit plank","match":"prefix"}],"more":true}]}`; no paging headers |
| GS61 | A | The test data | The MCP `search` tool with `{q, types, limit}` and `GET /search` with the same values, the same caller | The same answer, refusals included (mcp-parity MP101 style). `tools/list` lists `search` after the other generic read tools. The input schema is generated from `SearchReadInput`; the description of `types` lists the catalog's searchable entities, as a typed target lists its names (mcp-parity decision 2); `match` is an enum `exact`, `prefix`, `word` |
| GS62 | A | — | Regenerate the contracts | `contracts/openapi.json` has `GET /search` (operation id `search`) with its refusals, generated from `ReadRoutes`; (increment C, erratum 7) the web's generated types have `SearchResponse` and `SearchMatch`; no hand-written copy of the contract anywhere |
| GS63 | B | A journal numbered `2026/GJ 1` | `q=2026/gj` | `general-journal` hit id `2026/GJ 1` (unescaped, as `RecordLink.Of` gives it); `GET /records/general-journal/2026%2FGJ%201` opens it |

## 7. The palette (increment C)

The palette keeps its local items (commands, views, companies, settings; explain-palette-et E29–E33 unchanged) and
adds the company's records. **Placement rule:** a record group whose best hit is `exact` comes first, above the local
items (several such groups in the server's order); the local items follow, at most 8 while the text has two runes or
more; then every other record group in the server's order. **Group heading:** the title of a grid view whose query's
`QueryDefinition.Entity` is the group's entity (*Customers* / *Kliendid*); without one, the record type's label.

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS70 | C | The palette open in A | Type `p` and wait; then `o` and `h` within 200 ms of each other | No request for `p` (one rune). One request, `GET /search?q=poh&limit=5` with A's `X-Company-Id`, 200 ms after the last key; none for `po` |
| GS71 | C | The test data, UI in English | Type `pohja` | A heading *Customers* (et *Kliendid*), then *Pohja Kala AS* and *Põhja Puit OÜ*, each with its detail. Headings are not options |
| GS72 | C | GS71 | Arrow Down through the options; Enter on *Põhja Puit OÜ*; or a click on it | The active option moves over local items and hits and skips headings; the palette closes and `/records/customer/{C1's id}` opens. Escape closes the palette as today |
| GS73 | C | The test data (increment B shipped) | Type `si-1023`; type `cust` | `si-1023`: the `sales-invoice` group first, above the local items (its best hit is `exact`); Enter opens SI-1023. `cust`: the local items (the *Customers* view, …) first, any record group after them |
| GS74 | C | GS19's customers | Type `acme` | Under *Customers*, five hits and an option *Show all matches in Customers* (et *Näita kõiki vasteid: Kliendid*), which opens that grid view with `?q=acme`. Offered only when the group's `more` is true and that view's query has search |
| GS75 | C | A slow answer for `po` and a fast one for `poh`; or the person switches company while a search runs | Both answers arrive | Only the answer to the current text in the current company is shown; an older one is dropped |
| GS76 | C | The search is pending; then fails (5xx, network); then finds nothing while no local item matches | — | Pending: a quiet line *Searching records…* (et *Otsin kirjeid…*) under the local items. Failure: *Records could not be searched.* (et *Kirjeid ei õnnestunud otsida.*); local items still work. Nothing at all: *No matches.* as today, shown only once the search has answered |
| GS77 | C | — | Open the palette | Placeholder *Type a command, view, company or record* (et *Sisesta käsk, vaade, ettevõte või kirje*), amending explain-palette-et's text |
| GS78 | C | A server whose seam leaves out `customer` for the person | Type `pohja` | No *Customers* heading: the web shows what the server answers and decides nothing itself |

## 8. Performance

Targets for one company with **100 000 parties** (70 000 customers, 20 000 vendors, 10 000 contacts) and
**1 000 000 documents** (sales invoices and credit memos, purchase invoices, orders, journals).

| # | Inc. | Given | When | Then |
| --- | --- | --- | --- | --- |
| GS80 | A | The in-memory kernel with a `CountingStateStore`; 20 000 customers sharing ten three-character name prefixes and 50 000 toy parts | Every search of GS12–GS29 over all types, `limit` 5 and 20 | Per type at most 3 × 4 × (`limit` + 1) index rows, for a type with personal terms also `PersonalBudget`, and `WordBudget` for each different group of the later words of `q`, at most `WordGroups` = 4 of them (erratum 1: `acme oü` one, `ee 100 000 001` three, `kala uks aken laud tool sein` four, `acme` none); as many states, plus at most `limit` + 1 `Exact` streams; the count does not grow with the number of records (the same bound at 2 000 customers and 5 000 parts). The CI gate |
| GS81 | A (parties), B (all) | PostgreSQL 17, the benchmark tool's company of the sizes above, warm, on the reference machine (a developer laptop as in `tools/local-ci.sh`) | 1 000 searches of each kind: an exact document number, a document number prefix, a code, a non-personal name word, a three-character party name, a longer party name in the largest prefix group, a registration number of a legal person; a first start on the database without search indexes | Server time p95 ≤ 150 ms for each kind but the longer party name, ≤ 400 ms for it; `sales.post-invoice` commit time grows by at most 10 %; the index adds at most 4 entries per document on average. The first-start build of the `search.*` indexes is measured (time and peak memory) and reported: it runs under the list index build's lock, which blocks writers while it lasts. A benchmark run by hand and reported in the PR, not a CI gate |

## 9. Later: attachments and their content

Not in this spec. How it plugs in: an attachment's content is untrusted (design rule 7). The structured extraction
step (design doc, *Untrusted input*) returns typed fields only (document number, dates, amounts, the sender's
registration and VAT number); an `attachment` record type then gets a search source whose terms are those typed fields
(`Code` terms), exactly as in section 1. The free text of a PDF or OCR is never indexed into anything an agent reads or
decides on. Full-text search over that text for people would be a separate, person-only index (agent-redaction
decision 1) with its own erasure story (personal-data "Not in this increment": stored files); it needs Villem's
decision first.

## Invariants (property-tested)

- **No unreadable record.** Every hit opens with its type's record read in the same scope; no hit is of another
  company or of a type the readability predicate refuses (GS35).
- **No leak.** Two worlds that differ only in records of types the reader may not read give byte-identical answers,
  `more` included; a named unreadable type is refused exactly as an unknown one (GS33, GS34).
- **Deterministic.** The same committed state gives the same answer: twice, on the replayed kernel, on both kernels
  (GS23, GS52).
- **Oracle.** Within budget (as GS23 defines it) each group equals the brute-force answer over the cards (GS23).
- **Complete or said so.** In a world of any size, a type with `more` false has exactly the oracle's hits, and a type
  without a group has no match by the oracle (errata 1 and 9; GS25–GS29).
- **Exact first.** When at most `limit` records of a type match exactly by a `Code` term that is not personal or
  through `Exact`, all of them are among its hits, before every `prefix` and `word` hit (GS20).
- **Personal data.** No search entry holds more than three runes of a personal term; no term declared not personal
  reads a sealed member (GS3); after `person-data.erase` no search finds the erased party by any of its texts, on both
  kernels (GS41).
- **Untrusted text is never indexed** (GS3, GS4).
- **Simulate writes no entry** (GS50, GS51).

## Decisions

1. **Reuse the list index; no new engine, no new table.** Search entries are list index entries (paged-read-models),
   derived from committed state by a pure function, written in the commit, rebuilt from stored states, the same on
   both kernels, with the bounded prefix reads lookups already use.
2. **No PostgreSQL full-text search (`tsvector`) and no `pg_trgm` in this increment** (For Villem, point 1). Sealed
   personal texts may appear in an index only as three-character prefixes, so a `tsvector` or trigram over names
   would put personal data back in plaintext; the in-memory kernel would have to imitate PostgreSQL's parser,
   dictionaries and ranking; and #327 already defines the match people get in every list. **No new dependency.**
3. **The personal-data check masks the keys of non-personal terms of `search.*` indexes** (For Villem, point 2;
   amends personal-data decision 3). `PersonalDataKernel.CheckListIndex` already masks GUIDs, declared labels and
   option codes. For a `search.*` index it also masks the keys the kernel built from terms the card declares not
   personal: those texts come from members that are not sealed and are already plaintext in the stored state
   (`stream.state`), so refusing them protects nothing and refuses ordinary commands (GS6, GS7, GS9). The keys built
   from personal terms and the partitions are checked as for every list index, with windows compared folded (case and
   marks ignored). Whether a card declares a sealed member not personal is not checked at run time (GS8); GS3's
   sentinel sweep proves it for every shipped source, letterless sentinels included. The check also runs when a
   `search.*` index is rebuilt: a refused state is left out of that index and logged (index and stream, no text), and
   start goes on (GS57) — failing start would stop the books for a search bug, and writing the entry would store the
   personal text. The same kind of false refusal in today's document indexes (zero-padded number keys) is #752, not
   changed here.
4. **Tiers, not scores.** `Exact`, `Prefix`, `Word`, then the title, then the id: a total, explainable order with no
   weights to tune. "Contains" in the issue is read as #327's word-start match; a match inside a word (`hja` in
   *Põhja*) is not offered (open question 3). The order is a read's display order, not a business rule, so it has no
   decision slot (ADR 0041).
5. **Registration and VAT numbers of legal persons are found exactly through the party number index.** It already
   holds them as SHA-256 rows per company and leaves natural persons out (Villem, 2 Dec, personal-data 12 (w)); search
   reads a row and adds no hash. Natural persons' codes and every e-mail are found through their three-character
   group, matched in memory within `PersonalBudget`, so in a very large group they can be missed (open question 2). The
   groups that are read, and their rows, are in errata 1 and 9.
6. **Documents are found by their own identifiers, not by the party's name.** Indexing names on a million documents
   would multiply three-character groups of personal data and fill every name search with documents; the party's
   record lists its documents. Order states name the party only by id, so an order's detail is its date.
7. **Readability is a predicate the search core takes; the real per-type gate is increment D.** Today every member of
   a company reads every record type (`GET /records` checks only the company), so search can return nothing a member
   could not open. `GlobalSearch.SearchAsync` takes `Func<string, bool> readable`; the route passes
   `ISearchTypeAccess.MaySearch`, whose shipped implementation allows every type. The leak properties are proved
   against injected predicates now (GS32–GS35), so a real gate (ui-permissions "read permissions on lists", which
   must then apply to records, queries and lookups alike) plugs in without changing them. A named type the reader may
   not read is refused as an unknown type, so not even its existence is confirmed.
8. **Untrusted input is never indexed, for anyone.** A card may not read an `[UntrustedText]` member, and records of
   outside origin have no search source. One index for people and agents keeps agent-redaction decision 7 (no
   probing) by construction; people find inbox items, e-invoices and bank entries in their own lists.
9. **Agents get exactly what people get.** Titles and details come only from visible members, so the redactor has
   nothing to hide; an agent sees the hits its person would see over REST (GS37).
10. **An erased party leaves the index.** The erasing commit already rebuilds the list index entries of the states that
    hold the subject (personal-data decision 5); the kernel drops a card whose title reads `[erased]` and every personal
    term that does, so the party lists nowhere and documents that named it are still found by number.
11. **Results per type, `more` per type, no totals.** A count would cost a full read at a million documents; `more` is
    computed only over what the reader may read in that company.
12. **A GET like the other reads, but its text is never logged or traced** (GS46). `q` can be a person's name or
    personal code. The host's `LogRedaction` and the trace enrichment in `NewDay.ServiceDefaults` mask it; a test checks
    both.
13. **Two runes, five per type.** One rune matches almost everything; the palette shows five per type and a link to
    the full list. Agents may ask up to 20 per type and use the lists beyond that.
14. **Country-neutral.** The kernel knows terms, folds and tiers. The comparison key of registration and VAT numbers
    is `PartyDetails.Key`, country-neutral code of the core Finance module (no pack slot); the collation is the
    `company.collation` slot. No country, format or authority is named in the kernel.

## Changes to other specs and records

None is edited by this PR; each is made by the PRs of #122 under this spec's approval.

- **personal-data decision 3:** the list-index check masks, for `search.*` indexes, the keys of terms declared not
  personal, compares folded windows, and runs on their rebuilds (decision 3; For Villem, point 2).
- **list-usability-2 section 4:** the masked partition labels gain `|codes` and `|starts` for search indexes (GS45).
- **ADR 0015 (list indexes):** the `search.` name prefix is reserved for the kernel; the definition version of a
  search index is `LayoutVersion × 1000 + version`.
- **mcp-parity decision 3:** the generic read routes gain `GET /search` · `search` ·
  `SearchReadInput(string Q, string? Types, int? Limit)`: eight routes, not seven (the "seven" of `ReadRoutes.cs`
  and the count in `McpParityContractTests`).
- **paged-read-models "Not in this change":** full-text search is covered here.
- **explain-palette-et section 3:** the palette also shows records (section 7) and its placeholder changes (GS77);
  E29–E33 are unchanged for local items.
- **agent-redaction AR100:** its sweep of lookup labels extends to search cards (GS3).
- **The design doc's Global search row** (open question 1), only with Villem's label.

## Not in this spec

- Increment D: a per-type read gate (decision 7), and with it which types are gated (open question 5).
- Attachments' content, OCR and e-mail bodies (section 9).
- Records of untrusted origin (decision 8), custom field values, line descriptions, notes, reasons, interactions,
  partner (WebAssembly) record types.
- Searching documents by party name (decision 6); order and contract references (`CustomerReference`,
  `VendorReference`, a contract's `Reference`).
- Matches inside a word, typo tolerance on the server, words of `q` in any order (the palette's local search keeps
  them for local items).
- Searching across companies; a search history; saved searches; natural-language search.

## Open questions (with recommendations)

1. **The design doc says "PostgreSQL full-text search"** (For Villem, point 1). Recommend: accept, and change the row
   to "Search of records by codes, numbers and names (list index, accent-insensitive), respecting permissions, from
   the palette; attachments later" in a design-doc PR with Villem's label.
2. **Exact search of personal codes at scale (security, Villem).** A natural person's personal code, every e-mail and
   codes in a very large three-character group can be missed at 100 000 parties (GS81 measures it). The fix is a
   keyed ("blind") index: an HMAC of the whole code with a key kept outside the tenant database, like the
   personal-data keys; erasure already rebuilds the entries. Recommend: a follow-up issue for the keyed index, shared
   with the IBAN index personal-data defers to increment 2.
3. **Matching inside words and typos.** `pg_trgm` (PostgreSQL licence) could find `hja` in *Põhja* and tolerate typos,
   but only on terms that are not personal, and the in-memory kernel would need its own trigram code. Recommend: not
   now.
4. **Documents by party name.** Recommend: no (decision 6). Alternative: index the party's three-character prefixes on
   every document, about one more entry per word of the name per document.
5. **The per-type read gate (increment D).** Recommend: specify it with the ui-permissions follow-up "read permissions
   on lists", one gate for records, queries, lookups and search, and decide there which types it gates (for example
   resources or bank accounts).
6. **The search text elsewhere.** `q` of `/queries` and `/lookup` is in the URL too, and PostgreSQL's statement log
   (`log_statement`, `log_min_duration_statement`) can record the prefixes a search reads. **Over MCP the search text is
   only partly covered:** GS46 proves REST; the MCP library's own log at trace level can still hold the `q` of a `search`
   call ([Host](../system/components/Host.md)). Recommend: a follow-up that extends GS46's masking to every read route's
   query string and to the arguments of MCP calls, and keeps statement logging off or parameter-free in production.

## Errata (22 Dec 2026, from the review of increment A)

Decided by the orchestrator. Where an erratum and the text above differ, the erratum holds.

1. **The first group, then the later words' groups** (*Reading one type*, decision 5; the rule for later words was
   amended after the second review). The *group* of a text is its first three runes, all of it when shorter; a personal
   term is listed by its group only. A type with personal terms is read in two steps after the prefix reads:
   1. **The first group**: the group of the whole of `q`, in `|starts` and `|words`, at most `PersonalBudget` = 1 000 rows
      for the two together. A term matches when it, or its text from a word start, starts with the whole of `q`, so every
      match is in this group. If it is finished (erratum 9), nothing more is read: `acme oü` does not read every company
      named *… OÜ*.
   2. **The later words' groups**, only when step 1 ran out of rows before it was finished. For each word start of `q`
      after its first character (split as `|words` is, so `mari@example.com` has the later words `example.com` and `com`), in
      the order of the text and each different group once: the group of `q` from there on, in `|words` only, at most
      `GlobalSearch.WordBudget` = 500 rows **each**. Only the first `GlobalSearch.WordGroups` = 4 different groups are read:
      a text can have 49 later words. These rows never come out of the 1 000 of step 1. The read stops at the first of
      these groups that is finished; when all four are not, it stopped, even if a fifth word would have been rare.
   A record that matches `q` has an entry in **every** one of these groups: where the term holds the whole of `q`, it
   holds each later word too, at a word start. So one finished group, of either step, has shown every match: the
   answer is complete, and this type's read counts as not stopped. When none is finished, it stopped. A group that gives
   exactly its 500 rows is not known to have ended, so it counts as not finished, unless erratum 9 finishes it. The matches found on the way are kept in
   every case. A legal person's registration or VAT number found through `Exact` changes none of this: while its group is
   not finished, `more` stays true. There is no new index entry, layout version or rebuild. **Row bound** of a type with personal terms:
   3 × 4 × (`limit` + 1) + `PersonalBudget` + `WordBudget` × min(`WordGroups`, the number of different groups of the later
   words of `q`), so at most 3 000 rows and the prefix reads (GS80). For one word it is the bound as before.
2. **A type whose read stopped without a match is in the answer** (*Ranking*, decision 11): a group with no hits and
   `more` true, after the groups with hits, by entity name. The record looked for may exist. A type
   read to its end without a match has no group. A read that ends exactly at its bound counts as stopped, so `more` may
   promise a record there is not, never hide one. A type the reader may not read has no empty group either (GS34).
   **What the caller can do.** A longer text is no help by itself: of a name, an e-mail address or a personal code only the
   first three characters are looked up, so `kalamaja` reads what `kal` reads. These help, and the descriptions of the
   route and the tool say so:
   - another word of the name, added (`kala zulu`, step 2 of erratum 1) or alone (`zulu`): one word in few names is enough;
   - the record's own number, whole (erratum 9);
   - the whole registration or VAT number of a legal person: `Exact` finds it in the party number index. Not a natural
     person's, which that index does not hold;
   - the list of the type (`query`, for example `customer.list`) with the same `q`, page by page to the end: it reads
     every record, and finds a natural person's code too. It does not search e-mail addresses.
   A whole e-mail address is **not** looked up exactly. It is found when its first three characters, or those of a later
   word of it (its domain), are shared by few entries.
   A natural person's code typed with spaces (`480 0101 0007`) is not found: a personal term is matched as it is stored, and
   only the party number index drops spaces. The type then has no group, or an empty one with `more` if its read stopped.
3. **A source declares its personal terms**: `SearchDefinition.PersonalTerms` (`bool`, `init`, false by default) decides
   which types get the three-character read, not the sealed members of the state. A card that returns a personal term
   without the declaration is a fault of the source, refused as in GS57: the search would never read that term's group.
   GS3 also checks that each shipped source declares them exactly when its cards return them. `customer` and `vendor`
   declare them; in increment B `contact` and `resource` must.
4. **A source's version is 1 to 999** (GS1). The index's version is `LayoutVersion × 1000 + version`, so version 1000
   would equal version 0 of the next layout.
5. **GS43** starts from C1 without its e-mail address: `info@pohjapuit.ee` starts with *pohja* at a word, so after the
   renaming `pohja` would still, rightly, find C1.
6. **GS57's fault is the undeclared personal term** (erratum 3). A source cannot build a key itself, the kernel builds
   them from the card, so the fault as first written cannot be made. The outcome of the row is unchanged.
7. **GS62's half about the web's types moves to increment C.** The web's contract generator writes only the paths it is
   told to (GR28 of generated-module-routes); increment C, the first to use the route there, lets it write `/search` and
   amends GR28.
8. **Decision 3 and #752.** #752 landed first, so this change states how the two masks meet (personal-data decision 16):
   the keys of terms declared not personal are left out of the check of a `search.*` index as a whole, whatever they
   hold; the marks of `ListKeys.Number` play no part, because a search key is the folded text.
9. **When a group is finished: its personal part is enough** (second review). In a partition the keys of a group are in
   order, so with a group of three runes the entries of personal terms, whose key is exactly the group, come before every
   longer key; and only open terms have longer keys. The *personal part* of a group in a partition is therefore done
   when a page ends on a longer key, or the keys end. An open term that matches is under the whole of `q`, so the prefix
   reads show it. Hence a group is **finished** when, in each partition it is read in, either its keys were read to
   their end, or its personal part is done and the prefix reads ended. *The prefix reads ended* means that all three
   (`|codes`, `|starts`, `|words`) reached the end of their keys: not that they stopped at their bound, nor that they
   broke off because `limit` + 1 records matched. Reading a group stops as soon as it is finished. With a `q` of one or
   two runes in a group (the first group of `po`, the later word of `kala zu`) there is no such order, and only the end of the
   keys finishes it. So the whole number of a party, or a number that does not exist, is answered with `more` false
   although thousands of numbers share its first three characters (GS28, GS29).
